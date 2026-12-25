using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DailyCheckIn
{
    public class MainForm : Form
    {
        private AppConfig _config;
        private CheckInState _state;
        private readonly bool _isAutoStartLaunch;
        private readonly CheckInRunner _runner = new CheckInRunner();
        private CancellationTokenSource _cts;
        private bool _isRunning;
        private bool _reallyExit;

        private NotifyIcon _trayIcon;
        private Label _lblStatus;
        private TextBox _txtDoubaoPath;
        private CheckBox _chkAutoStart;
        private NumericUpDown _numDelay;
        private ComboBox _cmbPostAction;
        private CheckBox _chkOncePerDay;
        private CheckBox _chkMinToTray;
        private Button _btnRun;
        private Button _btnStop;
        private TextBox _txtLog;

        public MainForm(bool isAutoStartLaunch)
        {
            _isAutoStartLaunch = isAutoStartLaunch;
            _config = StorageManager.LoadConfig();
            _state = StorageManager.LoadState();

            AutoDetectPathIfEmpty();
            SyncAutoStartRegistry();

            InitializeUi();
            InitializeTray();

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
            this.Text = "豆包每日自动签到助手";
            this.Size = new Size(600, 540);
            this.MinimumSize = new Size(560, 480);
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
                Text = "开机自启与签到习惯",
                Location = new Point(pad, y),
                Size = new Size(this.ClientSize.Width - pad * 2, 108),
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
                Location = new Point(236, 28),
                AutoSize = true
            };
            _numDelay = new NumericUpDown
            {
                Minimum = 5,
                Maximum = 180,
                Value = Math.Max(5, Math.Min(180, _config.StartupDelaySeconds)),
                Location = new Point(328, 24),
                Width = 54
            };
            var lblPost = new Label
            {
                Text = "签完后:",
                Location = new Point(394, 28),
                AutoSize = true
            };
            _cmbPostAction = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(448, 24),
                Width = 104
            };
            _cmbPostAction.Items.AddRange(new object[] { "自动最小化", "保持打开", "关闭窗口" });
            _cmbPostAction.SelectedIndex = Math.Max(0, Math.Min(2, _config.PostAction));

            _chkOncePerDay = new CheckBox
            {
                Text = "每天仅自动签到一次（当天重启不重复打扰）",
                Checked = _config.OnlyOncePerDay,
                Location = new Point(14, 62),
                AutoSize = true
            };
            _chkMinToTray = new CheckBox
            {
                Text = "关闭窗口隐藏到托盘",
                Checked = _config.MinimizeToTray,
                Location = new Point(350, 62),
                AutoSize = true
            };

            EventHandler saveHandler = (s, e) => SaveUiToConfig();
            _chkAutoStart.CheckedChanged += saveHandler;
            _numDelay.ValueChanged += saveHandler;
            _cmbPostAction.SelectedIndexChanged += saveHandler;
            _chkOncePerDay.CheckedChanged += saveHandler;
            _chkMinToTray.CheckedChanged += saveHandler;

            grpSet.Controls.AddRange(new Control[]
            {
                _chkAutoStart, lblDelay, _numDelay, lblPost, _cmbPostAction,
                _chkOncePerDay, _chkMinToTray
            });
            this.Controls.Add(grpSet);
            y += 118;

            // 4. Action Buttons Row
            _btnRun = new Button
            {
                Text = "▶ 立即签到测试",
                Location = new Point(pad, y),
                Size = new Size(160, 36),
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold)
            };
            _btnRun.FlatAppearance.BorderSize = 0;
            _btnRun.Click += (s, e) => StartRunAsync(forceManual: true);

            _btnStop = new Button
            {
                Text = "停止",
                Location = new Point(pad + 172, y),
                Size = new Size(80, 36),
                Enabled = false
            };
            _btnStop.Click += (s, e) =>
            {
                if (_cts != null) _cts.Cancel();
                AppendLogSafe("已请求停止当前签到任务...");
            };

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
                RefreshStatusLabel();
                AppendLogSafe("已重置今日签到记录，下次开机会重新执行签到。");
            };

            this.Controls.AddRange(new Control[] { _btnRun, _btnStop, btnReset });
            y += 48;

            // 5. Log Box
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
            menu.Items.Add("立即执行签到", null, (s, e) => StartRunAsync(forceManual: true));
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
                Text = "豆包每日自动签到助手",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => ShowMainWindow();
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
            AppendLogSafe("豆包签到助手已启动。OCR 引擎状态：" + (RecognitionEngine.IsOcrAvailable() ? "Windows 原生中文 OCR 已就绪" : "不可用"));
            if (_isAutoStartLaunch)
            {
                this.WindowState = FormWindowState.Minimized;
                this.ShowInTaskbar = false;
                this.Hide();
                BeginStartupAutoCheckIn();
            }
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_reallyExit && _config.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                this.Hide();
                _trayIcon.ShowBalloonTip(2000, "豆包每日自动签到助手", "已隐藏到右下角托盘，明天开机仍会自动签到。", ToolTipIcon.Info);
                return;
            }
            if (_cts != null) _cts.Cancel();
            if (_trayIcon != null) _trayIcon.Visible = false;
        }

        public void ShowMainWindow()
        {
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

            _lblStatus.Text = done
                ? "✅ 今日已完成签到（" + _state.LastMessage + "）"
                : "⏳ 今日待签到（" + _state.LastMessage + "）";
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

                StartRunAsync(forceManual: false);
            });
        }

        private void StartRunAsync(bool forceManual)
        {
            if (_isRunning)
            {
                AppendLogSafe("当前已有签到任务正在运行中...");
                return;
            }

            if (this.InvokeRequired)
            {
                this.BeginInvoke(new Action(() => StartRunAsync(forceManual)));
                return;
            }

            SaveUiToConfig();
            SetButtonsRunning(true);
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            Task.Run(() =>
            {
                try
                {
                    var res = _runner.RunDoubao(_config, _state, forceManual, token);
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
            else if (res.Status == CheckResultStatus.NotFoundOrMaybeDone) { icon = "ℹ️"; hasIssue = true; }
            else if (res.Status == CheckResultStatus.Failed) { icon = "❌"; hasIssue = true; }

            string summary = icon + " 豆包：" + res.Message;
            AppendLogSafe("------ 本次结果 ------ " + summary);
            try
            {
                _trayIcon.ShowBalloonTip(
                    5000,
                    "豆包每日自动签到助手",
                    summary,
                    hasIssue ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }
            catch { }
        }
    }
}
