using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace DailyCheckIn
{
    public class SettingsForm : Form
    {
        private readonly AppConfig _config;
        private TextBox _txtPath;
        private ModernToggle _togAutoStart;
        private ModernToggle _togBgWatch;
        private ModernToggle _togOncePerDay;
        private ModernToggle _togMinToTray;
        private ModernToggle _togAutoUpdate;
        private NumericUpDown _numDelay;
        private DateTimePicker _dtpTime;
        private ComboBox _cmbPost;

        public SettingsForm(AppConfig config)
        {
            _config = config;
            InitializeUi();
        }

        private void InitializeUi()
        {
            Text = "高级设置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(516, 504);
            BackColor = ModernTheme.WindowBg;
            Font = new Font("Microsoft YaHei UI", 9.5f);

            Load += (s, e) => ModernTheme.ApplyWin11Chrome(this);

            int pad = 18;
            int cardW = ClientSize.Width - pad * 2;
            int y = 16;

            // Card 1: Doubao path
            var pathCard = new ModernCard { Location = new Point(pad, y), Size = new Size(cardW, 92) };
            var lblPathTitle = new Label
            {
                Text = "豆包客户端路径",
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                ForeColor = ModernTheme.TextPrimary,
                Location = new Point(16, 12),
                AutoSize = true
            };
            _txtPath = new TextBox
            {
                Text = _config.DoubaoPath,
                Location = new Point(16, 44),
                Width = cardW - 196,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Microsoft YaHei UI", 9f)
            };
            var btnBrowse = new ModernButton
            {
                Text = "浏览",
                Variant = ModernButtonVariant.Secondary,
                Location = new Point(cardW - 170, 40),
                Size = new Size(68, 30),
                Font = new Font("Microsoft YaHei UI", 8.8f)
            };
            btnBrowse.Click += (s, e) =>
            {
                using (var dlg = new OpenFileDialog())
                {
                    dlg.Title = "选择豆包主程序 (Doubao.exe)";
                    dlg.Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*";
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        _txtPath.Text = dlg.FileName;
                }
            };
            var btnAuto = new ModernButton
            {
                Text = "自动查找",
                Variant = ModernButtonVariant.Secondary,
                Location = new Point(cardW - 96, 40),
                Size = new Size(80, 30),
                Font = new Font("Microsoft YaHei UI", 8.8f)
            };
            btnAuto.Click += (s, e) =>
            {
                string found = AppLocator.FindDoubaoExe();
                if (!string.IsNullOrEmpty(found))
                {
                    _txtPath.Text = found;
                    MessageBox.Show(this, "已自动找到豆包：\n" + found, "查找成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show(this, "未自动检测到豆包，请点击「浏览」手动选择 Doubao.exe。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            pathCard.Controls.AddRange(new Control[] { lblPathTitle, _txtPath, btnBrowse, btnAuto });
            Controls.Add(pathCard);
            y += 104;

            // Card 2: Automation toggles (modern switches)
            var optCard = new ModernCard { Location = new Point(pad, y), Size = new Size(cardW, 318) };
            int ry = 16;

            _togAutoStart = AddToggleRow(optCard, ref ry, "开机自动签到", "随 Windows 登录启动，无需管理员权限", _config.AutoStart);
            _togBgWatch = AddToggleRow(optCard, ref ry, "不关机也自动签到", "次日解锁 / 唤醒或到设定时间自动检查", _config.EnableBackgroundWatch);
            _togOncePerDay = AddToggleRow(optCard, ref ry, "每天仅自动签到一次", "当天重启或解锁不再重复打扰", _config.OnlyOncePerDay);
            _togMinToTray = AddToggleRow(optCard, ref ry, "关闭窗口隐藏到托盘", "保持后台守护，不影响明天自动签到", _config.MinimizeToTray);
            _togAutoUpdate = AddToggleRow(optCard, ref ry, "自动检查并更新版本", "发现新版本后台自动下载并覆盖升级", _config.AutoCheckUpdate);

            // Bottom inline timing & post-action row inside optCard
            var sep = new Panel { Location = new Point(16, ry + 4), Size = new Size(cardW - 32, 1), BackColor = ModernTheme.Divider };
            optCard.Controls.Add(sep);
            ry += 16;

            var lblDelay = new Label { Text = "开机延迟(秒)", Location = new Point(16, ry + 4), AutoSize = true, ForeColor = ModernTheme.TextSecondary, Font = new Font("Microsoft YaHei UI", 8.8f) };
            _numDelay = new NumericUpDown
            {
                Minimum = 5,
                Maximum = 180,
                Value = Math.Max(5, Math.Min(180, _config.StartupDelaySeconds)),
                Location = new Point(106, ry),
                Width = 54
            };
            var lblTime = new Label { Text = "每日定时", Location = new Point(174, ry + 4), AutoSize = true, ForeColor = ModernTheme.TextSecondary, Font = new Font("Microsoft YaHei UI", 8.8f) };
            _dtpTime = new DateTimePicker
            {
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "HH:mm",
                ShowUpDown = true,
                Location = new Point(238, ry),
                Width = 68,
                Value = DateTime.Today.AddHours(_config.DailyCheckHour).AddMinutes(_config.DailyCheckMinute)
            };
            var lblPost = new Label { Text = "签完后", Location = new Point(320, ry + 4), AutoSize = true, ForeColor = ModernTheme.TextSecondary, Font = new Font("Microsoft YaHei UI", 8.8f) };
            _cmbPost = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(370, ry),
                Width = 94
            };
            _cmbPost.Items.AddRange(new object[] { "最小化", "保持打开", "关闭窗口" });
            _cmbPost.SelectedIndex = Math.Max(0, Math.Min(2, _config.PostAction));
            _dtpTime.Enabled = _togBgWatch.Checked;
            _togBgWatch.CheckedChanged += (s, e) => _dtpTime.Enabled = _togBgWatch.Checked;

            optCard.Controls.AddRange(new Control[] { lblDelay, _numDelay, lblTime, _dtpTime, lblPost, _cmbPost });
            Controls.Add(optCard);
            y += 332;

            // Bottom Save / Cancel buttons
            var btnCancel = new ModernButton
            {
                Text = "取消",
                Variant = ModernButtonVariant.Secondary,
                Location = new Point(ClientSize.Width - pad - 186, y),
                Size = new Size(86, 36)
            };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };

            var btnSave = new ModernButton
            {
                Text = "保存设置",
                Variant = ModernButtonVariant.Primary,
                Location = new Point(ClientSize.Width - pad - 92, y),
                Size = new Size(92, 36),
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold)
            };
            btnSave.Click += (s, e) =>
            {
                _config.DoubaoPath = _txtPath.Text.Trim();
                _config.AutoStart = _togAutoStart.Checked;
                _config.EnableBackgroundWatch = _togBgWatch.Checked;
                _config.OnlyOncePerDay = _togOncePerDay.Checked;
                _config.MinimizeToTray = _togMinToTray.Checked;
                _config.AutoCheckUpdate = _togAutoUpdate.Checked;
                _config.StartupDelaySeconds = (int)_numDelay.Value;
                _config.DailyCheckHour = _dtpTime.Value.Hour;
                _config.DailyCheckMinute = _dtpTime.Value.Minute;
                _config.PostAction = _cmbPost.SelectedIndex;
                DialogResult = DialogResult.OK;
                Close();
            };

            Controls.AddRange(new Control[] { btnCancel, btnSave });
        }

        private ModernToggle AddToggleRow(Control parent, ref int y, string title, string subtitle, bool initialValue)
        {
            var lblT = new Label
            {
                Text = title,
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                ForeColor = ModernTheme.TextPrimary,
                Location = new Point(16, y),
                AutoSize = true
            };
            var lblS = new Label
            {
                Text = subtitle,
                Font = new Font("Microsoft YaHei UI", 8.3f),
                ForeColor = ModernTheme.TextSecondary,
                Location = new Point(16, y + 20),
                AutoSize = true
            };
            var tog = new ModernToggle
            {
                Checked = initialValue,
                Location = new Point(parent.Width - 60, y + 8)
            };
            parent.Controls.AddRange(new Control[] { lblT, lblS, tog });
            y += 48;
            return tog;
        }
    }
}
