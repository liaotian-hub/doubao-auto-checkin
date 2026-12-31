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
        private Label _lblStatus;
        private TextBox _txtDoubaoPath;
        private CheckBox _chkAutoStart;
        private NumericUpDown _numDelay;
        private ComboBox _cmbPostAction;
        private CheckBox _chkOncePerDay;
        private CheckBox _chkMinToTray;
        private CheckBox _chkBackgroundWatch;
        private CheckBox _chkAutoUpdate;
        private DateTimePicker _dtpDailyTime;
        private Button _btnRun;
        private Button _btnStop;
        private Button _btnCheckUpdate;
        private Button _btnCopyLog;
        private Label _lblLogHeader;
        private TextBox _txtLog;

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
            RefreshStatusLabel();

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
            this.Text = "豆包每日自动签到助手 v" + StorageManager.AppVersion;
            this.Size = new Size(640, 620);
            this.MinimumSize = new Size(600, 550);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.BackColor = Color.FromArgb(247, 249, 252);
            this.Icon = CreateAppIcon();

            int pad = 16;
            int y = pad;

            // 1. Top Status Card
            var statusPanel = new Panel
            {
                Location = new Point(pad, y),
                Size = new Size(this.ClientSize.Width - pad * 2, 68),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            var lblTitle = new Label
            {
                Text = "豆包今日签到状态",
                Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                Location = new Point(14, 10),
                AutoSize = true
            };
            _lblStatus = new Label
            {
                Location = new Point(14, 36),
                AutoSize = true,
                ForeColor = Color.FromArgb(51, 65, 85)
            };
            statusPanel.Controls.AddRange(new Control[] { lblTitle, _lblStatus });
            this.Controls.Add(statusPanel);
            y += 80;

            // 2. App Path Group
            var grpApp = new GroupBox
            {
                Text = "豆包程序路径（发给同事会自动查找，也可手动选择）",
                Location = new Point(pad, y),
                Size = new Size(this.ClientSize.Width - pad * 2, 92),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Color.White
            };

            var lblPath = new Label
            {
                Text = "豆包路径:",
                Location = new Point(14, 28),
                AutoSize = true
            };
            _txtDoubaoPath = new TextBox
            {
                Text = _config.DoubaoPath,
                Location = new Point(88, 25),
                Width = grpApp.Width - 186,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            var btnBrowse = new Button
            {
                Text = "选择...",
                Location = new Point(grpApp.Width - 88, 23),
                Size = new Size(74, 28),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            btnBrowse.Click += (s, e) => BrowseExe();

            var btnAutoDetect = new Button
            {
                Text = "重新自动查找本机豆包路径",
                Location = new Point(88, 57),
                Size = new Size(190, 26)
            };
            btnAutoDetect.Click += (s, e) =>
            {
                string d = AppLocator.FindDoubaoExe();
                if (!string.IsNullOrEmpty(d)) _txtDoubaoPath.Text = d;
                SaveUiToConfig();
                AppendLogSafe("自动查找完成 -> 豆包: " + (string.IsNullOrEmpty(d) ? "未找到，请手动选择 Doubao.exe" : d));
            };

            grpApp.Controls.AddRange(new Control[] { lblPath, _txtDoubaoPath, btnBrowse, btnAutoDetect });
            this.Controls.Add(grpApp);
            y += 102;

            // 3. Settings Group
            var grpSet = new GroupBox
            {
                Text = "开机自启、不关机跨天签到、自动更新与窗口习惯",
                Location = new Point(pad, y),
                Size = new Size(this.ClientSize.Width - pad * 2, 174),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Color.White
            };

            _chkAutoStart = new CheckBox
            {
                Text = "开机自动签到（免管理员权限）",
                Checked = _config.AutoStart,
                Location = new Point(14, 26),
                AutoSize = true
            };
            var lblDelay = new Label
            {
                Text = "开机延迟(秒):",
                Location = new Point(242, 28),
                AutoSize = true
            };
            _numDelay = new NumericUpDown
            {
                Minimum = 5,
                Maximum = 180,
                Value = Math.Max(5, Math.Min(180, _config.StartupDelaySeconds)),
                Location = new Point(334, 24),
                Width = 54
            };
            var lblPost = new Label
            {
                Text = "签完后:",
                Location = new Point(402, 28),
                AutoSize = true
            };
            _cmbPostAction = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(456, 24),
                Width = 108
            };
            _cmbPostAction.Items.AddRange(new object[] { "自动最小化", "保持打开", "关闭窗口" });
            _cmbPostAction.SelectedIndex = Math.Max(0, Math.Min(2, _config.PostAction));

            // New row in v1.1.0: Non-shutdown / cross-day / unlock auto check-in
            _chkBackgroundWatch = new CheckBox
            {
                Text = "不关机也自动签到（次日解锁/唤醒，或每天定时巡检）",
                Checked = _config.EnableBackgroundWatch,
                Location = new Point(14, 62),
                AutoSize = true
            };
            var lblTime = new Label
            {
                Text = "定时:",
                Location = new Point(414, 64),
                AutoSize = true
            };
            _dtpDailyTime = new DateTimePicker
            {
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "HH:mm",
                ShowUpDown = true,
                Location = new Point(456, 60),
                Width = 76,
                Value = DateTime.Today.AddHours(_config.DailyCheckHour).AddMinutes(_config.DailyCheckMinute)
            };

            _chkOncePerDay = new CheckBox
            {
                Text = "每天仅自动签到一次（当天重启/解锁不重复打扰）",
                Checked = _config.OnlyOncePerDay,
                Location = new Point(14, 98),
                AutoSize = true
            };
            _chkMinToTray = new CheckBox
            {
                Text = "关闭窗口隐藏到托盘",
                Checked = _config.MinimizeToTray,
                Location = new Point(382, 98),
                AutoSize = true
            };
            _chkAutoUpdate = new CheckBox
            {
                Text = "自动检查更新（发现新版本自动下载并覆盖升级）",
                Checked = _config.AutoCheckUpdate,
                Location = new Point(14, 132),
                AutoSize = true
            };

            EventHandler saveHandler = (s, e) => SaveUiToConfig();
            _chkAutoStart.CheckedChanged += saveHandler;
            _numDelay.ValueChanged += saveHandler;
            _cmbPostAction.SelectedIndexChanged += saveHandler;
            _chkBackgroundWatch.CheckedChanged += (s, e) =>
            {
                _dtpDailyTime.Enabled = _chkBackgroundWatch.Checked;
                SaveUiToConfig();
            };
            _dtpDailyTime.ValueChanged += saveHandler;
            _chkOncePerDay.CheckedChanged += saveHandler;
            _chkMinToTray.CheckedChanged += saveHandler;
            _chkAutoUpdate.CheckedChanged += saveHandler;
            _dtpDailyTime.Enabled = _chkBackgroundWatch.Checked;

            grpSet.Controls.AddRange(new Control[]
            {
                _chkAutoStart, lblDelay, _numDelay, lblPost, _cmbPostAction,
                _chkBackgroundWatch, lblTime, _dtpDailyTime,
                _chkOncePerDay, _chkMinToTray, _chkAutoUpdate
            });
            this.Controls.Add(grpSet);
            y += 184;

            // 4. Action Buttons Row
            _btnRun = new Button
            {
                Text = "▶ 立即签到测试",
                Location = new Point(pad, y),
                Size = new Size(155, 36),
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold)
            };
            _btnRun.FlatAppearance.BorderSize = 0;
            _btnRun.Click += (s, e) => StartRunAsync(forceManual: true, triggerReason: "手动测试");

            _btnStop = new Button
            {
                Text = "停止",
                Location = new Point(pad + 165, y),
                Size = new Size(72, 36),
                Enabled = false
            };
            _btnStop.Click += (s, e) =>
            {
                if (_cts != null) _cts.Cancel();
                AppendLogSafe("已请求停止当前签到任务...");
            };

            _btnCheckUpdate = new Button
            {
                Text = "检查更新",
                Location = new Point(pad + 247, y),
                Size = new Size(92, 36)
            };
            _btnCheckUpdate.Click += (s, e) => CheckAndApplyUpdateAsync(manual: true);

            var btnReset = new Button
            {
                Text = "重置今日状态",
                Location = new Point(this.ClientSize.Width - pad - 116, y),
                Size = new Size(116, 36),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            btnReset.Click += (s, e) =>
            {
                _state = new CheckInState();
                StorageManager.SaveState(_state);
                ResetDailyAutoRetryState();
                RefreshStatusLabel();
                AppendLogSafe("已重置今日签到记录，下次触发时会重新执行签到。");
            };

            this.Controls.AddRange(new Control[] { _btnRun, _btnStop, _btnCheckUpdate, btnReset });
            y += 46;

            // 5. Log Feedback Header Bar
            _lblLogHeader = new Label
            {
                Text = "运行日志（遇到问题可点右侧按钮一键复制反馈）",
                Location = new Point(pad, y + 6),
                AutoSize = true,
                ForeColor = Color.FromArgb(71, 85, 105),
                Font = new Font("Microsoft YaHei UI", 8.8f)
            };

            _btnCopyLog = new Button
            {
                Text = "📋 复制日志反馈",
                Location = new Point(this.ClientSize.Width - pad - 224, y),
                Size = new Size(124, 28),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.FromArgb(241, 245, 249),
                FlatStyle = FlatStyle.Flat
            };
            _btnCopyLog.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            _btnCopyLog.Click += (s, e) => CopyDiagnosticReportToClipboard(showTrayTip: false);

            var btnOpenLogDir = new Button
            {
                Text = "打开日志目录",
                Location = new Point(this.ClientSize.Width - pad - 94, y),
                Size = new Size(94, 28),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            btnOpenLogDir.Click += (s, e) =>
            {
                try { Process.Start("explorer.exe", StorageManager.LogDir); } catch { }
            };

            this.Controls.AddRange(new Control[] { _lblLogHeader, _btnCopyLog, btnOpenLogDir });
            y += 34;

            // 6. Log Box
            _txtLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Location = new Point(pad, y),
                Size = new Size(this.ClientSize.Width - pad * 2, this.ClientSize.Height - y - pad),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Color.FromArgb(15, 23, 42),
                ForeColor = Color.FromArgb(226, 232, 240),
                Font = new Font("Consolas", 9f)
            };
            this.Controls.Add(_txtLog);
        }

        private void InitializeTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开主界面", null, (s, e) => ShowMainWindow());
            menu.Items.Add("立即执行签到", null, (s, e) => StartRunAsync(forceManual: true, triggerReason: "托盘手动触发"));
            menu.Items.Add("检查更新", null, (s, e) => CheckAndApplyUpdateAsync(manual: true));
            menu.Items.Add("📋 复制日志反馈", null, (s, e) => CopyDiagnosticReportToClipboard(showTrayTip: true));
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
            // 1. Cross-day periodic check timer (every 2 minutes)
            _watchTimer = new System.Windows.Forms.Timer();
            _watchTimer.Interval = 2 * 60 * 1000;
            _watchTimer.Tick += WatchTimer_Tick;
            _watchTimer.Start();

            // 2. Listen for Windows unlock & sleep/hibernate resume events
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
            {
                HandleWakeOrUnlockEvent("检测到系统解锁");
            }
        }

        private void SystemEvents_PowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                HandleWakeOrUnlockEvent("检测到电脑从睡眠/休眠唤醒");
            }
        }

        private void HandleWakeOrUnlockEvent(string reason)
        {
            if (!_config.EnableBackgroundWatch) return;

            string today = StorageManager.TodayString();
            if (_lastObservedDate != today)
            {
                _lastObservedDate = today;
                ResetDailyAutoRetryState();
                RefreshStatusLabel();
            }

            // Avoid triggering in the middle of the night (00:00 - 05:59) if someone briefly wakes PC
            if (DateTime.Now.Hour < 6)
            {
                return;
            }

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
                RefreshStatusLabel();
                AppendLogSafe("已跨入新的一天 (" + today + ")，等待解锁或到达定时时间后自动签到。");
            }

            // Daily background auto-update check (at most once per day)
            if (_config.AutoCheckUpdate && _lastUpdateCheckDate != today && NativeWin32.IsNetworkConnected())
            {
                _lastUpdateCheckDate = today;
                CheckAndApplyUpdateAsync(manual: false);
            }

            if (!_config.EnableBackgroundWatch) return;
            if (!CanAutoTriggerNow(today)) return;

            // Check whether current time has reached the configured daily check-in time
            DateTime now = DateTime.Now;
            DateTime targetToday = DateTime.Today.AddHours(_config.DailyCheckHour).AddMinutes(_config.DailyCheckMinute);
            if (now < targetToday) return;

            // Only trigger when desktop is unlocked and network is connected
            if (!NativeWin32.IsDesktopUnlocked() || !NativeWin32.IsNetworkConnected()) return;

            StartRunAsync(forceManual: false, triggerReason: string.Format("跨天定时巡检({0:D2}:{1:D2})", _config.DailyCheckHour, _config.DailyCheckMinute));
        }

        private bool CanAutoTriggerNow(string today)
        {
            if (_isRunning) return false;
            if (_config.OnlyOncePerDay && _state.LastDate == today) return false;

            if (_autoRetryDate != today)
            {
                ResetDailyAutoRetryState();
            }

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
                using (var br = new SolidBrush(Color.FromArgb(37, 99, 235)))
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
            AppendLogSafe(string.Format("豆包签到助手 v{0} 已启动。OCR 状态：{1} | 跨天守护：{2}（每日 {3:D2}:{4:D2} 及解锁）| 自动更新：{5}",
                StorageManager.AppVersion,
                RecognitionEngine.IsOcrAvailable() ? "Windows 原生中文 OCR 已就绪" : "不可用",
                _config.EnableBackgroundWatch ? "已开启" : "已关闭",
                _config.DailyCheckHour,
                _config.DailyCheckMinute,
                _config.AutoCheckUpdate ? "已开启" : "已关闭"));

            if (_isJustUpdated)
            {
                AppendLogSafe("🎉 已自动更新至最新版本 v" + StorageManager.AppVersion + "！");
                try
                {
                    _trayIcon.ShowBalloonTip(4000, "豆包每日自动签到助手", "已自动更新至最新版本 v" + StorageManager.AppVersion + "！", ToolTipIcon.Info);
                }
                catch { }
            }

            if (_isAutoStartLaunch)
            {
                this.WindowState = FormWindowState.Minimized;
                this.ShowInTaskbar = false;
                this.Hide();
                BeginStartupAutoCheckIn();
            }

            // Schedule a gentle startup update check after 12s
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
                _trayIcon.ShowBalloonTip(2500, "豆包每日自动签到助手", "已隐藏到右下角托盘。无论明天是否关机，解锁或到点后都会自动签到。", ToolTipIcon.Info);
                return;
            }
            UnhookBackgroundWatchers();
            if (_cts != null) _cts.Cancel();
            if (_trayIcon != null) _trayIcon.Visible = false;
        }

        public void ShowMainWindow()
        {
            RefreshStatusLabel();
            this.ShowInTaskbar = true;
            this.Show();
            if (this.WindowState == FormWindowState.Minimized)
                this.WindowState = FormWindowState.Normal;
            this.Activate();
        }

        private void BrowseExe()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择豆包主程序 (Doubao.exe)";
                dlg.Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*";
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _txtDoubaoPath.Text = dlg.FileName;
                    SaveUiToConfig();
                }
            }
        }

        private void SaveUiToConfig()
        {
            _config.DoubaoPath = _txtDoubaoPath.Text.Trim();
            _config.AutoStart = _chkAutoStart.Checked;
            _config.StartupDelaySeconds = (int)_numDelay.Value;
            _config.PostAction = _cmbPostAction.SelectedIndex;
            _config.OnlyOncePerDay = _chkOncePerDay.Checked;
            _config.MinimizeToTray = _chkMinToTray.Checked;
            _config.EnableBackgroundWatch = _chkBackgroundWatch.Checked;
            _config.DailyCheckHour = _dtpDailyTime.Value.Hour;
            _config.DailyCheckMinute = _dtpDailyTime.Value.Minute;
            _config.AutoCheckUpdate = _chkAutoUpdate.Checked;
            StorageManager.SaveConfig(_config);
            SyncAutoStartRegistry();
        }

        private void RefreshStatusLabel()
        {
            if (this.InvokeRequired)
            {
                this.BeginInvoke(new Action(RefreshStatusLabel));
                return;
            }
            string today = StorageManager.TodayString();
            bool done = _state.LastDate == today;
            string pendingHint = (_autoRetryDate == today && _autoFailCountToday > 0 && !string.IsNullOrWhiteSpace(_state.LastMessage))
                ? _state.LastMessage
                : "等待开机/解锁/定时触发或点击测试";

            _lblStatus.Text = done
                ? "✅ 今日已完成签到（" + _state.LastMessage + "）"
                : "⏳ 今日待签到（" + pendingHint + "）";
            _lblStatus.ForeColor = done ? Color.FromArgb(22, 163, 74) : Color.FromArgb(180, 83, 9);
        }

        private void AppendLogSafe(string msg)
        {
            if (_txtLog == null || _txtLog.IsDisposed) return;
            if (_txtLog.InvokeRequired)
            {
                _txtLog.BeginInvoke(new Action<string>(AppendLogSafe), msg);
                return;
            }
            _txtLog.AppendText(string.Format("[{0}] {1}{2}", DateTime.Now.ToString("HH:mm:ss"), msg, Environment.NewLine));
        }

        private void SetButtonsRunning(bool running)
        {
            if (this.InvokeRequired)
            {
                this.BeginInvoke(new Action<bool>(SetButtonsRunning), running);
                return;
            }
            _isRunning = running;
            _btnRun.Enabled = !running;
            _btnStop.Enabled = running;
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

                AppendLogSafe("开机自启模式：等待桌面解锁与网络就绪...");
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

            SaveUiToConfig();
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
                        // User explicitly closed/minimized Doubao -> stop bothering them for the rest of today!
                        string today = StorageManager.TodayString();
                        if (_autoRetryDate != today) ResetDailyAutoRetryState();
                        _autoFailCountToday = MaxAutoAttemptsPerDay;
                        AppendLogSafe("已尊重你的操作，今天不再自动弹出豆包（如需补签可手动点击「立即签到测试」）。");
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
                            AppendLogSafe("今日自动尝试已达上限 (" + MaxAutoAttemptsPerDay + " 次)，今日不再自动弹窗打扰，可手动点击「立即签到测试」重试。");
                        }
                        else
                        {
                            AppendLogSafe(string.Format("本次未完成签到，将在 {0} 分钟后自动重试（今日第 {1}/{2} 次，避开开机卡顿高峰）。",
                                cooldownMin, _autoFailCountToday, MaxAutoAttemptsPerDay));
                        }
                    }
                    else if (res != null && res.CountsAsDoneToday)
                    {
                        ResetDailyAutoRetryState();
                    }

                    RefreshStatusLabel();
                    ShowSummaryBalloon(res);
                }
                catch (Exception ex)
                {
                    AppendLogSafe("执行异常：" + ex.Message);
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
            AppendLogSafe("------ 本次结果 ------ " + summary);
            UpdateLogFeedbackBanner(hasIssue);
            if (hasIssue)
            {
                AppendLogSafe("💡 如需反馈问题，请点击上方「📋 复制日志反馈」按钮，直接粘贴发给开发者即可精准排查。");
            }
            try
            {
                _trayIcon.ShowBalloonTip(
                    5000,
                    "豆包每日自动签到助手",
                    hasIssue ? (summary + "\n（右键托盘可一键复制日志反馈）") : summary,
                    hasIssue ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }
            catch { }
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
                _lblLogHeader.Text = "⚠️ 检测到异常/未完成，可点右侧「📋 复制日志反馈」发给开发者排查";
                _lblLogHeader.ForeColor = Color.FromArgb(180, 83, 9);
            }
            else
            {
                _lblLogHeader.Text = "运行日志（遇到问题可点右侧按钮一键复制反馈）";
                _lblLogHeader.ForeColor = Color.FromArgb(71, 85, 105);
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

                AppendLogSafe("✅ 已复制完整诊断日志（含版本号/系统环境/最近 80 行脱敏日志）到剪贴板，直接粘贴发送即可！");

                if (_btnCopyLog != null && !_btnCopyLog.IsDisposed)
                {
                    _btnCopyLog.Text = "✅ 已复制反馈！";
                    var resetTimer = new System.Windows.Forms.Timer { Interval = 2500 };
                    resetTimer.Tick += (s, e) =>
                    {
                        resetTimer.Stop();
                        resetTimer.Dispose();
                        if (_btnCopyLog != null && !_btnCopyLog.IsDisposed)
                            _btnCopyLog.Text = "📋 复制日志反馈";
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
                AppendLogSafe("复制日志失败：" + ex.Message);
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
                    if (manual) AppendLogSafe("正在检查 GitHub 最新版本（当前 v" + StorageManager.AppVersion + "）...");
                    var res = AutoUpdater.CheckForUpdate(StorageManager.AppVersion);
                    if (!res.Success)
                    {
                        if (manual)
                        {
                            AppendLogSafe("检查更新失败：" + res.ErrorMessage);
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
                            AppendLogSafe("✅ 当前已是最新版本 v" + StorageManager.AppVersion + "（远程最新 v" + res.LatestVersion + "）。");
                            ShowTrayInfo("当前已是最新版本 v" + StorageManager.AppVersion + "。", ToolTipIcon.Info);
                        }
                        else
                        {
                            StorageManager.AppendLog("后台检查更新：当前已是最新版本 v" + StorageManager.AppVersion);
                        }
                        return;
                    }

                    AppendLogSafe(string.Format("🚀 发现新版本 v{0}（当前 v{1}），正在自动下载并覆盖升级...", res.LatestVersion, StorageManager.AppVersion));
                    ShowTrayInfo("发现新版本 v" + res.LatestVersion + "，正在后台下载并自动更新...", ToolTipIcon.Info);

                    if (manual) SetUpdateButtonState(false, "下载中...");
                    string newExePath = AutoUpdater.DownloadNewExe(res.DownloadUrl, res.AssetName, res.ChecksumsUrl, StorageManager.AppVersion);
                    AppendLogSafe("✅ 新版本下载并校验通过，准备覆盖旧版本并自动重启...");

                    // If a check-in run is currently active, wait for it to finish before restarting
                    var waitSw = Stopwatch.StartNew();
                    while (_isRunning && waitSw.Elapsed.TotalSeconds < 60)
                    {
                        Thread.Sleep(500);
                    }

                    bool restartSilent = !manual && !this.Visible;
                    if (AutoUpdater.LaunchSelfReplaceAndRestart(newExePath, Application.ExecutablePath, restartSilent))
                    {
                        AppendLogSafe("正在退出旧版本以完成覆盖升级...");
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
                    AppendLogSafe("自动更新出错：" + ex.Message);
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
