using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DailyCheckIn
{
    public class MainForm : Form
    {
        private AppConfig _config;
        private CheckInState _state;
        private readonly bool _isAutoStartLaunch;
        private readonly bool _isJustUpdated;
        private readonly CheckInRunner _runner = new CheckInRunner();
        private CancellationTokenSource _cts;
        private bool _isRunning;
        private bool _isUpdating;
        private bool _reallyExit;
        private string _lastUpdateCheckDate = "";

        // Background cross-day & unlock/resume monitor
        private System.Windows.Forms.Timer _watchTimer;
        private string _lastObservedDate;
        private string _autoRetryDate = "";
        private int _autoFailCountToday;
        private DateTime _nextAutoRetryAfterUtc = DateTime.MinValue;
        private bool _unlockTriggerPending;
        private readonly object _triggerLock = new object();

        private const int MaxAutoAttemptsPerDay = 3;
        private static readonly int[] AutoRetryCooldownMinutes = new[] { 5, 15, 30 };

        private NotifyIcon _trayIcon;
        private StatusBadgeCircle _heroBadge;
        private Label _lblHeroTitle;
        private Label _lblHeroSub;
        private Label _lblGuardPills;
        private Label _lblFooterPath;
        private Label _lblLogHeader;
        private ModernButton _btnRun;
        private ModernButton _btnCheckUpdate;
        private ModernButton _btnSettings;
        private ModernButton _btnReset;
        private ModernButton _btnCopyLog;
        private ModernButton _btnOpenLogDir;
        private RichTextBox _txtLog;

        public MainForm(bool isAutoStartLaunch, bool isJustUpdated)
        {
            _isAutoStartLaunch = isAutoStartLaunch;
            _isJustUpdated = isJustUpdated;
            _config = StorageManager.LoadConfig();
            _state = StorageManager.LoadState();
            _lastObservedDate = StorageManager.TodayString();

            AutoDetectPathIfEmpty();
            SyncAutoStartRegistry();

            InitializeUi();
            InitializeTray();
            InitializeBackgroundWatchers();

            _runner.OnLog += AppendLogSafe;
            RefreshUiSummary();

            this.Load += MainForm_Load;
            this.FormClosing += MainForm_FormClosing;
        }

        private void AutoDetectPathIfEmpty()
        {
            if (string.IsNullOrWhiteSpace(_config.DoubaoPath) || !File.Exists(_config.DoubaoPath))
            {
                string found = AppLocator.FindDoubaoExe();
                if (!string.IsNullOrEmpty(found))
                {
                    _config.DoubaoPath = found;
                    StorageManager.SaveConfig(_config);
                }
            }
        }

        private void SyncAutoStartRegistry()
        {
            AppLocator.SetAutoStart(_config.AutoStart, Application.ExecutablePath);
        }

        private void InitializeUi()
        {
            this.Text = "豆包每日自动签到助手";
            this.ClientSize = new Size(560, 480);
            this.MinimumSize = new Size(520, 440);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.BackColor = ModernTheme.WindowBg;
            this.Icon = CreateAppIcon();

            int pad = 20;
            int contentW = ClientSize.Width - pad * 2;
            int y = 16;

            // 1. Hero Status Card (clean Apple / Fluent style)
            var heroCard = new ModernCard
            {
                Location = new Point(pad, y),
                Size = new Size(contentW, 134),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            _heroBadge = new StatusBadgeCircle
            {
                Location = new Point(20, 22),
                Size = new Size(46, 46)
            };

            _lblHeroTitle = new Label
            {
                Text = "等待今日签到",
                Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
                ForeColor = ModernTheme.TextPrimary,
                Location = new Point(78, 20),
                Size = new Size(contentW - 216, 26),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            _lblHeroSub = new Label
            {
                Text = "准备就绪",
                Font = new Font("Microsoft YaHei UI", 9f),
                ForeColor = ModernTheme.TextSecondary,
                Location = new Point(79, 48),
                Size = new Size(contentW - 216, 22),
                AutoEllipsis = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            _btnRun = new ModernButton
            {
                Text = "▶ 立即签到",
                Variant = ModernButtonVariant.Primary,
                CornerRadius = 10,
                Location = new Point(contentW - 126, 26),
                Size = new Size(106, 38),
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _btnRun.Click += (s, e) =>
            {
                if (_isRunning)
                {
                    if (_cts != null) _cts.Cancel();
                    AppendLogSafe("已请求停止当前签到任务...");
                }
                else
                {
                    StartRunAsync(forceManual: true, triggerReason: "手动测试");
                }
            };

            var heroDivider = new Panel
            {
                Location = new Point(20, 86),
                Size = new Size(contentW - 40, 1),
                BackColor = ModernTheme.Divider,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            _lblGuardPills = new Label
            {
                Location = new Point(20, 99),
                Size = new Size(contentW - 40, 22),
                Font = new Font("Microsoft YaHei UI", 8.8f),
                ForeColor = ModernTheme.TextSecondary,
                AutoEllipsis = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            heroCard.Controls.AddRange(new Control[]
            {
                _heroBadge, _lblHeroTitle, _lblHeroSub, _btnRun, heroDivider, _lblGuardPills
            });
            Controls.Add(heroCard);
            y += 148;

            // 2. Clean Secondary Action Row (no cluttered checkboxes!)
            _btnSettings = new ModernButton
            {
                Text = "⚙ 高级设置",
                Variant = ModernButtonVariant.Secondary,
                Location = new Point(pad, y),
                Size = new Size(106, 34),
                Font = new Font("Microsoft YaHei UI", 9f)
            };
            _btnSettings.Click += (s, e) => OpenSettingsDialog();

            _btnCheckUpdate = new ModernButton
            {
                Text = "检查更新",
                Variant = ModernButtonVariant.Secondary,
                Location = new Point(pad + 116, y),
                Size = new Size(92, 34),
                Font = new Font("Microsoft YaHei UI", 9f)
            };
            _btnCheckUpdate.Click += (s, e) => CheckAndApplyUpdateAsync(manual: true);

            _btnReset = new ModernButton
            {
                Text = "重置今日状态",
                Variant = ModernButtonVariant.Secondary,
                Location = new Point(pad + 218, y),
                Size = new Size(108, 34),
                Font = new Font("Microsoft YaHei UI", 9f)
            };
            _btnReset.Click += (s, e) =>
            {
                _state = new CheckInState();
                StorageManager.SaveState(_state);
                ResetDailyAutoRetryState();
                RefreshUiSummary();
                AppendLogSafe("已重置今日签到状态，下次触发时会重新签到。");
            };

            Controls.AddRange(new Control[] { _btnSettings, _btnCheckUpdate, _btnReset });
            y += 48;

            // 3. Modern Soft Log Card
            var logCard = new ModernCard
            {
                Location = new Point(pad, y),
                Size = new Size(contentW, ClientSize.Height - y - 36),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };

            _lblLogHeader = new Label
            {
                Text = "运行动态",
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                ForeColor = ModernTheme.TextPrimary,
                Location = new Point(16, 13),
                Size = new Size(contentW - 252, 22),
                AutoEllipsis = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            _btnCopyLog = new ModernButton
            {
                Text = "复制日志反馈",
                Variant = ModernButtonVariant.Secondary,
                CornerRadius = 7,
                Location = new Point(contentW - 226, 9),
                Size = new Size(108, 28),
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _btnCopyLog.Click += (s, e) => CopyDiagnosticReportToClipboard(showTrayTip: false);

            _btnOpenLogDir = new ModernButton
            {
                Text = "日志目录",
                Variant = ModernButtonVariant.Ghost,
                CornerRadius = 7,
                Location = new Point(contentW - 112, 9),
                Size = new Size(96, 28),
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _btnOpenLogDir.Click += (s, e) =>
            {
                try { Process.Start("explorer.exe", StorageManager.LogDir); } catch { }
            };

            var logDivider = new Panel
            {
                Location = new Point(16, 44),
                Size = new Size(contentW - 32, 1),
                BackColor = ModernTheme.Divider,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            _txtLog = new RichTextBox
            {
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                Location = new Point(16, 52),
                Size = new Size(contentW - 32, logCard.Height - 64),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = ModernTheme.CardBg,
                ForeColor = ModernTheme.LogText,
                Font = new Font("Microsoft YaHei UI", 8.6f),
                DetectUrls = false
            };

            logCard.Controls.AddRange(new Control[] { _lblLogHeader, _btnCopyLog, _btnOpenLogDir, logDivider, _txtLog });
            Controls.Add(logCard);

            // 4. Subtle Footer Status Line
            _lblFooterPath = new Label
            {
                Location = new Point(pad + 2, ClientSize.Height - 28),
                Size = new Size(contentW - 4, 20),
                Font = new Font("Microsoft YaHei UI", 8.2f),
                ForeColor = ModernTheme.TextMuted,
                AutoEllipsis = true,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            Controls.Add(_lblFooterPath);
        }

        private void OpenSettingsDialog()
        {
            using (var dlg = new SettingsForm(_config))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    StorageManager.SaveConfig(_config);
                    SyncAutoStartRegistry();
                    RefreshUiSummary();
                    AppendLogSafe("已保存最新设置。");
                }
            }
        }

        private void InitializeTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开主界面", null, (s, e) => ShowMainWindow());
            menu.Items.Add("立即执行签到", null, (s, e) => StartRunAsync(forceManual: true, triggerReason: "托盘手动触发"));
            menu.Items.Add("检查更新", null, (s, e) => CheckAndApplyUpdateAsync(manual: true));
            menu.Items.Add("复制日志反馈", null, (s, e) => CopyDiagnosticReportToClipboard(showTrayTip: true));
            menu.Items.Add("打开日志文件夹", null, (s, e) =>
            {
                try { Process.Start("explorer.exe", StorageManager.LogDir); } catch { }
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出程序", null, (s, e) =>
            {
                _reallyExit = true;
                _trayIcon.Visible = false;
                Application.Exit();
            });

            _trayIcon = new NotifyIcon
            {
                Icon = CreateAppIcon(),
                Text = "豆包每日自动签到助手 v" + StorageManager.AppVersion,
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => ShowMainWindow();
        }

        private void InitializeBackgroundWatchers()
        {
            _watchTimer = new System.Windows.Forms.Timer();
            _watchTimer.Interval = 2 * 60 * 1000;
            _watchTimer.Tick += WatchTimer_Tick;
            _watchTimer.Start();

            try
            {
                SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;
                SystemEvents.PowerModeChanged += SystemEvents_PowerModeChanged;
            }
            catch { }
        }

        private void UnhookBackgroundWatchers()
        {
            try
            {
                if (_watchTimer != null)
                {
                    _watchTimer.Stop();
                    _watchTimer.Dispose();
                    _watchTimer = null;
                }
            }
            catch { }

            try
            {
                SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch;
                SystemEvents.PowerModeChanged -= SystemEvents_PowerModeChanged;
            }
            catch { }
        }

        private void SystemEvents_SessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.SessionLogon)
                HandleWakeOrUnlockEvent("检测到系统解锁");
        }

        private void SystemEvents_PowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
                HandleWakeOrUnlockEvent("检测到电脑从睡眠/休眠唤醒");
        }

        private void HandleWakeOrUnlockEvent(string reason)
        {
            if (!_config.EnableBackgroundWatch) return;

            string today = StorageManager.TodayString();
            if (_lastObservedDate != today)
            {
                _lastObservedDate = today;
                ResetDailyAutoRetryState();
                RefreshUiSummary();
            }

            if (DateTime.Now.Hour < 6) return;
            if (!CanAutoTriggerNow(today)) return;

            lock (_triggerLock)
            {
                if (_unlockTriggerPending || _isRunning) return;
                _unlockTriggerPending = true;
            }

            Task.Run(() =>
            {
                try
                {
                    AppendLogSafe(reason + "，且今日尚未签到，等待 15 秒系统与网络稳定后自动签到...");
                    var sw = Stopwatch.StartNew();
                    while ((!NativeWin32.IsDesktopUnlocked() || !NativeWin32.IsNetworkConnected()) && sw.Elapsed.TotalSeconds < 120)
                    {
                        Thread.Sleep(2000);
                    }
                    Thread.Sleep(15000);

                    string curToday = StorageManager.TodayString();
                    if (_config.EnableBackgroundWatch && CanAutoTriggerNow(curToday) && NativeWin32.IsDesktopUnlocked())
                    {
                        StartRunAsync(forceManual: false, triggerReason: reason);
                    }
                }
                finally
                {
                    lock (_triggerLock)
                    {
                        _unlockTriggerPending = false;
                    }
                }
            });
        }

        private void WatchTimer_Tick(object sender, EventArgs e)
        {
            string today = StorageManager.TodayString();
            if (_lastObservedDate != today)
            {
                _lastObservedDate = today;
                ResetDailyAutoRetryState();
                RefreshUiSummary();
                AppendLogSafe("已跨入新的一天 (" + today + ")，等待解锁或到达定时时间后自动签到。");
            }

            if (_config.AutoCheckUpdate && _lastUpdateCheckDate != today && NativeWin32.IsNetworkConnected())
            {
                _lastUpdateCheckDate = today;
                CheckAndApplyUpdateAsync(manual: false);
            }

            if (!_config.EnableBackgroundWatch) return;
            if (!CanAutoTriggerNow(today)) return;

            DateTime now = DateTime.Now;
            DateTime targetToday = DateTime.Today.AddHours(_config.DailyCheckHour).AddMinutes(_config.DailyCheckMinute);
            if (now < targetToday) return;

            if (!NativeWin32.IsDesktopUnlocked() || !NativeWin32.IsNetworkConnected()) return;

            StartRunAsync(forceManual: false, triggerReason: string.Format("跨天定时巡检({0:D2}:{1:D2})", _config.DailyCheckHour, _config.DailyCheckMinute));
        }

        private bool CanAutoTriggerNow(string today)
        {
            if (_isRunning) return false;
            if (_config.OnlyOncePerDay && _state.LastDate == today) return false;
            if (_autoRetryDate != today) ResetDailyAutoRetryState();
            if (_autoFailCountToday >= MaxAutoAttemptsPerDay) return false;
            if (DateTime.UtcNow < _nextAutoRetryAfterUtc) return false;
            return true;
        }

        private void ResetDailyAutoRetryState()
        {
            _autoRetryDate = StorageManager.TodayString();
            _autoFailCountToday = 0;
            _nextAutoRetryAfterUtc = DateTime.MinValue;
        }

        private static Icon CreateAppIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var br = new SolidBrush(ModernTheme.Primary))
                {
                    g.FillEllipse(br, 2, 2, 28, 28);
                }
                using (var pen = new Pen(Color.White, 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawLines(pen, new[] { new Point(9, 16), new Point(14, 21), new Point(23, 11) });
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        private void MainForm_Load(object sender, EventArgs e)
        {
            ModernTheme.ApplyWin11Chrome(this);

            AppendLogSafe(string.Format("豆包签到助手 v{0} 已就绪（Windows 原生 OCR：{1}）",
                StorageManager.AppVersion,
                RecognitionEngine.IsOcrAvailable() ? "正常" : "不可用"));

            if (_isJustUpdated)
            {
                AppendLogSafe("🎉 已自动更新至最新版本 v" + StorageManager.AppVersion + "！");
                ShowTrayInfo("已自动更新至最新版本 v" + StorageManager.AppVersion + "！", ToolTipIcon.Info);
            }

            if (_isAutoStartLaunch)
            {
                this.WindowState = FormWindowState.Minimized;
                this.ShowInTaskbar = false;
                this.Hide();
                BeginStartupAutoCheckIn();
            }

            if (_config.AutoCheckUpdate)
            {
                Task.Run(() =>
                {
                    Thread.Sleep(12000);
                    string today = StorageManager.TodayString();
                    if (_lastUpdateCheckDate != today && NativeWin32.IsNetworkConnected())
                    {
                        _lastUpdateCheckDate = today;
                        CheckAndApplyUpdateAsync(manual: false);
                    }
                });
            }
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_reallyExit && _config.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                this.Hide();
                ShowTrayInfo("已隐藏到右下角托盘继续守护，明天自动签到不受影响。", ToolTipIcon.Info);
                return;
            }
            UnhookBackgroundWatchers();
            if (_cts != null) _cts.Cancel();
            if (_trayIcon != null) _trayIcon.Visible = false;
        }

        public void ShowMainWindow()
        {
            RefreshUiSummary();
            this.ShowInTaskbar = true;
            this.Show();
            if (this.WindowState == FormWindowState.Minimized)
                this.WindowState = FormWindowState.Normal;
            this.Activate();
        }

        private void RefreshUiSummary()
        {
            if (this.InvokeRequired)
            {
                this.BeginInvoke(new Action(RefreshUiSummary));
                return;
            }

            string today = StorageManager.TodayString();
            bool done = (_state.LastDate == today);

            if (_isRunning)
            {
                _heroBadge.VisualState = HeroVisualState.Running;
                _lblHeroTitle.Text = "正在执行自动签到...";
                _lblHeroTitle.ForeColor = ModernTheme.Primary;
                _lblHeroSub.Text = "请稍候，完成后将自动最小化豆包窗口";
            }
            else if (done)
            {
                _heroBadge.VisualState = HeroVisualState.Done;
                _lblHeroTitle.Text = "今日已完成签到";
                _lblHeroTitle.ForeColor = ModernTheme.TextPrimary;
                _lblHeroSub.Text = string.IsNullOrWhiteSpace(_state.LastMessage) ? "已确认领完今日免费额度" : _state.LastMessage;
            }
            else
            {
                _heroBadge.VisualState = HeroVisualState.Pending;
                _lblHeroTitle.Text = "等待今日自动签到";
                _lblHeroTitle.ForeColor = ModernTheme.TextPrimary;
                string hint = (_autoRetryDate == today && _autoFailCountToday > 0 && !string.IsNullOrWhiteSpace(_state.LastMessage))
                    ? _state.LastMessage
                    : "将在开机、解锁或到达定时时间后自动完成";
                _lblHeroSub.Text = hint;
            }

            string[] postNames = new[] { "签完最小化", "签完保持打开", "签完关闭窗口" };
            string postDesc = (_config.PostAction >= 0 && _config.PostAction < postNames.Length) ? postNames[_config.PostAction] : "签完最小化";
            string guardText = string.Format("● {0}   ·   ● {1}   ·   ● {2}   ·   ● {3}",
                _config.AutoStart ? "开机自启" : "未开机自启",
                _config.EnableBackgroundWatch ? string.Format("每日 {0:D2}:{1:D2} / 解锁守护", _config.DailyCheckHour, _config.DailyCheckMinute) : "跨天守护已关",
                postDesc,
                _config.AutoCheckUpdate ? "自动更新" : "手动更新");
            _lblGuardPills.Text = guardText;

            bool hasExe = !string.IsNullOrWhiteSpace(_config.DoubaoPath) && File.Exists(_config.DoubaoPath);
            _lblFooterPath.Text = string.Format("v{0}  ·  豆包：{1}",
                StorageManager.AppVersion,
                hasExe ? _config.DoubaoPath : "未自动识别（请点「⚙ 高级设置」指定）");
        }

        private void AppendLogSafe(string msg)
        {
            if (_txtLog == null || _txtLog.IsDisposed) return;
            if (_txtLog.InvokeRequired)
            {
                _txtLog.BeginInvoke(new Action<string>(AppendLogSafe), msg);
                return;
            }

            string ts = DateTime.Now.ToString("HH:mm:ss");
            _txtLog.SelectionStart = _txtLog.TextLength;
            _txtLog.SelectionLength = 0;
            _txtLog.SelectionColor = ModernTheme.TextMuted;
            _txtLog.AppendText(ts + "  ");

            Color msgColor = ModernTheme.LogText;
            if (msg.Contains("✅") || msg.Contains("🎉")) msgColor = ModernTheme.Success;
            else if (msg.Contains("❌")) msgColor = ModernTheme.Danger;
            else if (msg.Contains("⚠️") || msg.Contains("💡")) msgColor = ModernTheme.Warning;
            else if (msg.Contains("⚡") || msg.Contains("🎯") || msg.Contains("🚀")) msgColor = ModernTheme.Primary;

            _txtLog.SelectionColor = msgColor;
            _txtLog.AppendText(msg + Environment.NewLine);
            _txtLog.ScrollToCaret();
        }

        private void SetButtonsRunning(bool running)
        {
            if (this.InvokeRequired)
            {
                this.BeginInvoke(new Action<bool>(SetButtonsRunning), running);
                return;
            }
            _isRunning = running;
            _btnRun.Text = running ? "■ 停止签到" : "▶ 立即签到";
            _btnRun.Variant = running ? ModernButtonVariant.Danger : ModernButtonVariant.Primary;
            _btnSettings.Enabled = !running;
            _btnReset.Enabled = !running;
            RefreshUiSummary();
        }

        private void BeginStartupAutoCheckIn()
        {
            Task.Run(() =>
            {
                string today = StorageManager.TodayString();
                if (_config.OnlyOncePerDay && _state.LastDate == today)
                {
                    AppendLogSafe("开机检测：豆包今日已签到，无需打扰。");
                    return;
                }

                AppendLogSafe("开机自启：等待桌面解锁与网络就绪...");
                var waitSw = Stopwatch.StartNew();
                while ((!NativeWin32.IsDesktopUnlocked() || !NativeWin32.IsNetworkConnected()) && waitSw.Elapsed.TotalSeconds < 180)
                {
                    Thread.Sleep(2000);
                }

                int delay = Math.Max(5, _config.StartupDelaySeconds);
                AppendLogSafe(string.Format("系统已就绪，将在 {0} 秒后自动签到豆包...", delay));
                Thread.Sleep(delay * 1000);

                StartRunAsync(forceManual: false, triggerReason: "开机自启");
            });
        }

        private void StartRunAsync(bool forceManual, string triggerReason)
        {
            if (this.InvokeRequired)
            {
                this.BeginInvoke(new Action(() => StartRunAsync(forceManual, triggerReason)));
                return;
            }

            if (_isRunning)
            {
                AppendLogSafe("当前已有签到任务正在运行中...");
                return;
            }

            SetButtonsRunning(true);
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            AppendLogSafe("触发来源：" + triggerReason);

            Task.Run(() =>
            {
                try
                {
                    var res = _runner.RunDoubao(_config, _state, forceManual, token);
                    if (!forceManual && res != null && res.Status == CheckResultStatus.UserDismissed)
                    {
                        string today = StorageManager.TodayString();
                        if (_autoRetryDate != today) ResetDailyAutoRetryState();
                        _autoFailCountToday = MaxAutoAttemptsPerDay;
                        AppendLogSafe("已尊重你的操作，今天不再自动弹出豆包（如需补签可手动点「立即签到」）。");
                    }
                    else if (!forceManual && res != null && !res.CountsAsDoneToday && res.Status != CheckResultStatus.Skipped)
                    {
                        string today = StorageManager.TodayString();
                        if (_autoRetryDate != today) ResetDailyAutoRetryState();
                        int cooldownMin = AutoRetryCooldownMinutes[Math.Min(_autoFailCountToday, AutoRetryCooldownMinutes.Length - 1)];
                        _autoFailCountToday++;
                        _nextAutoRetryAfterUtc = DateTime.UtcNow.AddMinutes(cooldownMin);
                        if (_autoFailCountToday >= MaxAutoAttemptsPerDay)
                        {
                            AppendLogSafe("今日自动尝试已达上限 (" + MaxAutoAttemptsPerDay + " 次)，今日不再自动打扰。");
                        }
                        else
                        {
                            AppendLogSafe(string.Format("本次未完成签到，将在 {0} 分钟后自动重试（第 {1}/{2} 次）。",
                                cooldownMin, _autoFailCountToday, MaxAutoAttemptsPerDay));
                        }
                    }
                    else if (res != null && res.CountsAsDoneToday)
                    {
                        ResetDailyAutoRetryState();
                    }

                    ShowSummaryBalloon(res);
                }
                catch (Exception ex)
                {
                    AppendLogSafe("❌ 执行异常：" + ex.Message);
                    UpdateLogFeedbackBanner(true);
                }
                finally
                {
                    SetButtonsRunning(false);
                }
            });
        }

        private void ShowSummaryBalloon(CheckResult res)
        {
            if (res == null) return;
            string icon = "✅";
            bool hasIssue = false;
            if (res.Status == CheckResultStatus.Skipped) icon = "⏭️";
            else if (res.Status == CheckResultStatus.UserDismissed) icon = "⏸️";
            else if (res.Status == CheckResultStatus.NotFoundOrMaybeDone) { icon = "ℹ️"; hasIssue = true; }
            else if (res.Status == CheckResultStatus.Failed) { icon = "❌"; hasIssue = true; }

            string summary = icon + " 豆包：" + res.Message;
            AppendLogSafe("结果：" + summary);
            UpdateLogFeedbackBanner(hasIssue);
            if (hasIssue)
            {
                AppendLogSafe("💡 如遇问题，请点击上方「复制日志反馈」直接粘贴发给开发者排查。");
            }
            ShowTrayInfo(hasIssue ? (summary + "\n（右键托盘可一键复制日志反馈）") : summary,
                hasIssue ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        private void UpdateLogFeedbackBanner(bool hasIssue)
        {
            if (_lblLogHeader == null || _lblLogHeader.IsDisposed) return;
            if (_lblLogHeader.InvokeRequired)
            {
                _lblLogHeader.BeginInvoke(new Action<bool>(UpdateLogFeedbackBanner), hasIssue);
                return;
            }
            if (hasIssue)
            {
                _lblLogHeader.Text = "⚠️ 检测到异常 · 可点右侧复制日志反馈";
                _lblLogHeader.ForeColor = ModernTheme.Warning;
            }
            else
            {
                _lblLogHeader.Text = "运行动态";
                _lblLogHeader.ForeColor = ModernTheme.TextPrimary;
            }
        }

        private void CopyDiagnosticReportToClipboard(bool showTrayTip)
        {
            if (this.InvokeRequired)
            {
                this.BeginInvoke(new Action<bool>(CopyDiagnosticReportToClipboard), showTrayTip);
                return;
            }

            try
            {
                var scr = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds : Rectangle.Empty;
                int dpiPercent = 100;
                try
                {
                    using (var g = this.CreateGraphics())
                    {
                        dpiPercent = (int)Math.Round(g.DpiX / 96.0 * 100.0);
                    }
                }
                catch { }
                string env = string.Format("主屏 {0}x{1}, DPI={2}%, OCR={3}",
                    scr.Width, scr.Height, dpiPercent, RecognitionEngine.IsOcrAvailable() ? "已就绪" : "不可用");

                string report = StorageManager.BuildDiagnosticReport(_config, _state, _txtLog != null ? _txtLog.Text : "", env);
                Clipboard.SetText(report);

                AppendLogSafe("✅ 已复制脱敏诊断日志到剪贴板，直接粘贴发送即可排查问题！");

                if (_btnCopyLog != null && !_btnCopyLog.IsDisposed)
                {
                    _btnCopyLog.Text = "✓ 已复制";
                    var resetTimer = new System.Windows.Forms.Timer { Interval = 2500 };
                    resetTimer.Tick += (s, e) =>
                    {
                        resetTimer.Stop();
                        resetTimer.Dispose();
                        if (_btnCopyLog != null && !_btnCopyLog.IsDisposed)
                            _btnCopyLog.Text = "复制日志反馈";
                    };
                    resetTimer.Start();
                }

                if (showTrayTip)
                {
                    ShowTrayInfo("已复制诊断日志到剪贴板，直接粘贴发送即可排查问题。", ToolTipIcon.Info);
                }
            }
            catch (Exception ex)
            {
                AppendLogSafe("❌ 复制日志失败：" + ex.Message);
            }
        }

        private void CheckAndApplyUpdateAsync(bool manual)
        {
            if (_isUpdating)
            {
                if (manual) AppendLogSafe("正在检查/下载更新中，请稍候...");
                return;
            }
            _isUpdating = true;
            if (manual) SetUpdateButtonState(false, "检查中...");

            Task.Run(() =>
            {
                try
                {
                    if (manual) AppendLogSafe("正在检查最新版本（当前 v" + StorageManager.AppVersion + "）...");
                    var res = AutoUpdater.CheckForUpdate(StorageManager.AppVersion);
                    if (!res.Success)
                    {
                        if (manual)
                        {
                            AppendLogSafe("⚠️ 检查更新失败：" + res.ErrorMessage);
                            ShowTrayInfo("检查更新失败，请检查网络连接。", ToolTipIcon.Warning);
                        }
                        else
                        {
                            StorageManager.AppendLog("后台检查更新跳过：" + res.ErrorMessage);
                        }
                        return;
                    }

                    if (!res.HasUpdate)
                    {
                        if (manual)
                        {
                            AppendLogSafe("✅ 当前已是最新版本 v" + StorageManager.AppVersion + "。");
                            ShowTrayInfo("当前已是最新版本 v" + StorageManager.AppVersion + "。", ToolTipIcon.Info);
                        }
                        else
                        {
                            StorageManager.AppendLog("后台检查更新：当前已是最新版本 v" + StorageManager.AppVersion);
                        }
                        return;
                    }

                    AppendLogSafe(string.Format("🚀 发现新版本 v{0}（当前 v{1}），正在后台下载并覆盖升级...", res.LatestVersion, StorageManager.AppVersion));
                    ShowTrayInfo("发现新版本 v" + res.LatestVersion + "，正在下载并自动升级...", ToolTipIcon.Info);

                    if (manual) SetUpdateButtonState(false, "下载中...");
                    string newExePath = AutoUpdater.DownloadNewExe(res.DownloadUrl, res.AssetName, res.ChecksumsUrl, StorageManager.AppVersion);
                    AppendLogSafe("✅ 新版本校验通过，正在覆盖升级并自动重启...");

                    var waitSw = Stopwatch.StartNew();
                    while (_isRunning && waitSw.Elapsed.TotalSeconds < 60)
                    {
                        Thread.Sleep(500);
                    }

                    bool restartSilent = !manual && !this.Visible;
                    if (AutoUpdater.LaunchSelfReplaceAndRestart(newExePath, Application.ExecutablePath, restartSilent))
                    {
                        this.BeginInvoke(new Action(() =>
                        {
                            _reallyExit = true;
                            UnhookBackgroundWatchers();
                            if (_trayIcon != null) _trayIcon.Visible = false;
                            Application.Exit();
                        }));
                    }
                    else
                    {
                        AppendLogSafe("❌ 启动自动覆盖更新脚本失败，请稍后重试或前往 GitHub 手动下载。");
                    }
                }
                catch (Exception ex)
                {
                    AppendLogSafe("❌ 自动更新出错：" + ex.Message);
                    if (manual) ShowTrayInfo("更新失败：" + ex.Message, ToolTipIcon.Warning);
                }
                finally
                {
                    _isUpdating = false;
                    if (manual) SetUpdateButtonState(true, "检查更新");
                }
            });
        }

        private void SetUpdateButtonState(bool enabled, string text)
        {
            if (_btnCheckUpdate == null || _btnCheckUpdate.IsDisposed) return;
            if (_btnCheckUpdate.InvokeRequired)
            {
                _btnCheckUpdate.BeginInvoke(new Action<bool, string>(SetUpdateButtonState), enabled, text);
                return;
            }
            _btnCheckUpdate.Enabled = enabled;
            _btnCheckUpdate.Text = text;
        }

        private void ShowTrayInfo(string message, ToolTipIcon icon)
        {
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.ShowBalloonTip(4000, "豆包每日自动签到助手", message, icon);
                }
            }
            catch { }
        }
    }
}
