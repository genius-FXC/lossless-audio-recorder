using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace LosslessRecorder
{
    internal sealed class StereoMeterControl : Control
    {
        private float _peakL;
        private float _peakR;
        private float _holdL;
        private float _holdR;
        private bool _clipped;

        public StereoMeterControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.FromArgb(24, 28, 36);
            Height = 36;
        }

        public void UpdateLevels(float peakL, float peakR, bool clipped)
        {
            _peakL = Clamp01(peakL);
            _peakR = Clamp01(peakR);
            _holdL = (_peakL >= _holdL) ? _peakL : Math.Max(0f, _holdL - 0.015f);
            _holdR = (_peakR >= _holdR) ? _peakR : Math.Max(0f, _holdR - 0.015f);
            _clipped = clipped;
            Invalidate();
        }

        public void Reset()
        {
            _peakL = 0f;
            _peakR = 0f;
            _holdL = 0f;
            _holdR = 0f;
            _clipped = false;
            Invalidate();
        }

        private static float Clamp01(float v)
        {
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }

        private static float LinearToMeterRatio(float peak)
        {
            if (peak <= 0.0005f) return 0f;
            double db = 20.0 * Math.Log10(peak); // -66..0 dB
            double norm = (db + 60.0) / 60.0;
            if (norm < 0.0) norm = 0.0;
            if (norm > 1.0) norm = 1.0;
            return (float)norm;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float sc = Math.Max(1.0f, g.DpiX / 96.0f);

            using (SolidBrush bg = new SolidBrush(Color.FromArgb(22, 25, 33)))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            int labelWidth = (int)Math.Round(24 * sc);
            int clipW = (int)Math.Round(42 * sc);
            int rightPad = _clipped ? (clipW + (int)Math.Round(10 * sc)) : (int)Math.Round(8 * sc);
            int barX = labelWidth;
            int barW = Math.Max(40, Width - labelWidth - rightPad);
            int barH = Math.Max(8, (int)Math.Round(10 * sc));
            int gap = Math.Max(4, (int)Math.Round(6 * sc));
            int totalH = barH * 2 + gap;
            int yL = Math.Max(2, (Height - totalH) / 2);
            int yR = yL + barH + gap;

            using (Font f = new Font("Microsoft YaHei UI", 7.5f, FontStyle.Bold))
            using (SolidBrush txtBrush = new SolidBrush(Color.FromArgb(148, 160, 178)))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString("L", f, txtBrush, new RectangleF(0, yL, labelWidth, barH), sf);
                g.DrawString("R", f, txtBrush, new RectangleF(0, yR, labelWidth, barH), sf);
            }

            DrawChannelBar(g, barX, yL, barW, barH, LinearToMeterRatio(_peakL), LinearToMeterRatio(_holdL));
            DrawChannelBar(g, barX, yR, barW, barH, LinearToMeterRatio(_peakR), LinearToMeterRatio(_holdR));

            if (_clipped)
            {
                int clipH = (int)Math.Round(18 * sc);
                Rectangle clipRect = new Rectangle(Width - clipW - (int)Math.Round(4 * sc), (Height - clipH) / 2, clipW, clipH);
                using (SolidBrush cb = new SolidBrush(Color.FromArgb(229, 72, 77)))
                using (Font cf = new Font("Microsoft YaHei UI", 7f, FontStyle.Bold))
                using (SolidBrush wf = new SolidBrush(Color.White))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.FillRectangle(cb, clipRect);
                    g.DrawString("CLIP", cf, wf, clipRect, sf);
                }
            }
        }

        private static void DrawChannelBar(Graphics g, int x, int y, int width, int height, float ratio, float holdRatio)
        {
            Rectangle track = new Rectangle(x, y, width, height);
            using (SolidBrush trackBrush = new SolidBrush(Color.FromArgb(38, 43, 55)))
            {
                g.FillRectangle(trackBrush, track);
            }

            int fillW = (int)Math.Round(width * ratio);
            if (fillW > 0)
            {
                using (LinearGradientBrush grad = new LinearGradientBrush(
                    track,
                    Color.FromArgb(46, 204, 113),
                    Color.FromArgb(231, 76, 60),
                    LinearGradientMode.Horizontal))
                {
                    ColorBlend blend = new ColorBlend();
                    blend.Colors = new Color[]
                    {
                        Color.FromArgb(46, 204, 113),
                        Color.FromArgb(52, 211, 153),
                        Color.FromArgb(245, 166, 35),
                        Color.FromArgb(231, 76, 60)
                    };
                    blend.Positions = new float[] { 0.0f, 0.72f, 0.88f, 1.0f };
                    grad.InterpolationColors = blend;
                    g.FillRectangle(grad, x, y, fillW, height);
                }
            }

            if (holdRatio > 0.01f)
            {
                int holdX = x + Math.Min(width - 2, (int)Math.Round(width * holdRatio));
                using (SolidBrush holdBrush = new SolidBrush(Color.FromArgb(235, 240, 248)))
                {
                    g.FillRectangle(holdBrush, holdX, y, 2, height);
                }
            }
        }
    }

    internal sealed class MainForm : Form
    {
        private const int WM_HOTKEY = 0x0312;
        private const int HOTKEY_RECORD = 0x1001;
        private const int HOTKEY_PAUSE = 0x1002;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;

        private readonly LoopbackRecorder _recorder = new LoopbackRecorder();
        private readonly Timer _uiTimer = new Timer();

        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _trayToggleRecordItem;
        private ToolStripMenuItem _trayTogglePauseItem;
        private Icon _iconIdle;
        private Icon _iconRecording;
        private Icon _iconPaused;

        private RadioButton _rbSystem;
        private RadioButton _rbProcess;
        private ComboBox _cbDevice;
        private ComboBox _cbProcess;
        private Button _btnRefresh;
        private Label _lblProcessHint;

        private ComboBox _cbFormat;
        private TextBox _txtOutputDir;
        private Button _btnBrowseDir;
        private Button _btnOpenDir;

        private Label _lblHealth;
        private StereoMeterControl _vuMeter;
        private Label _lblTimer;
        private Label _lblFileSize;
        private Label _lblStatus;

        private Button _btnRecord;
        private Button _btnPause;
        private CheckBox _chkTopMost;

        private Panel _pnlLastFile;
        private Label _lblLastFile;
        private Button _btnRevealLast;
        private Button _btnPlayLast;

        private string _lastSavedPath;
        private bool _allowRealExit;
        private bool _shownTrayTipOnce;
        private bool _hotkeysRegistered;
        private float _scale = 1.0f;

        private int S(int px)
        {
            return (int)Math.Round(px * _scale);
        }

        private static readonly Color BgDark = Color.FromArgb(21, 24, 30);
        private static readonly Color CardBg = Color.FromArgb(30, 34, 43);
        private static readonly Color InputBg = Color.FromArgb(40, 46, 58);
        private static readonly Color TextPrimary = Color.FromArgb(242, 244, 248);
        private static readonly Color TextMuted = Color.FromArgb(154, 164, 178);
        private static readonly Color AccentRed = Color.FromArgb(229, 72, 77);
        private static readonly Color AccentGreen = Color.FromArgb(46, 204, 113);
        private static readonly Color AccentAmber = Color.FromArgb(245, 166, 35);
        private static readonly Color BtnNeutral = Color.FromArgb(48, 55, 69);

        public MainForm()
        {
            using (Graphics g = CreateGraphics())
            {
                _scale = Math.Max(1.0f, g.DpiX / 96.0f);
            }

            Text = "无损内录 · Lossless Recorder";
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular);
            BackColor = BgDark;
            ForeColor = TextPrimary;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(S(506), S(560));

            _iconIdle = CreateTrayIcon(Color.FromArgb(45, 212, 191), false, false);
            _iconRecording = CreateTrayIcon(AccentRed, true, false);
            _iconPaused = CreateTrayIcon(AccentAmber, false, true);
            Icon = _iconIdle;

            BuildUi();
            BuildTray();

            _recorder.RecordingError += OnRecordingError;
            _recorder.RecordingStopped += OnRecordingStopped;

            _uiTimer.Interval = 60;
            _uiTimer.Tick += OnUiTimerTick;
            _uiTimer.Start();

            RefreshDevicesAndProcesses();
            UpdateDiagnostics();
            UpdateUiState();
        }

        private void BuildUi()
        {
            int pad = S(14);
            int contentW = ClientSize.Width - pad * 2;
            int y = S(12);

            // Header row
            Label lblTitle = new Label();
            lblTitle.Text = "无损音频内录挂件";
            lblTitle.Font = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold);
            lblTitle.ForeColor = TextPrimary;
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(pad, y);
            Controls.Add(lblTitle);

            _chkTopMost = new CheckBox();
            _chkTopMost.Text = "窗口置顶";
            _chkTopMost.ForeColor = TextMuted;
            _chkTopMost.AutoSize = true;
            int topMostW = TextRenderer.MeasureText(_chkTopMost.Text, Font).Width + S(26);
            _chkTopMost.Location = new Point(ClientSize.Width - pad - topMostW, y + S(3));
            _chkTopMost.CheckedChanged += delegate { TopMost = _chkTopMost.Checked; };
            Controls.Add(_chkTopMost);

            y += S(34);

            // Card 1: Capture Source
            Panel cardSource = CreateCard(pad, y, contentW, S(136));
            Controls.Add(cardSource);

            Label lblSrcTitle = CreateSectionLabel("1. 录制来源（WASAPI 原生数字内录，免虚拟声卡）", S(12), S(10));
            cardSource.Controls.Add(lblSrcTitle);

            _rbSystem = new RadioButton();
            _rbSystem.Text = "整机全部声音";
            _rbSystem.Checked = true;
            _rbSystem.AutoSize = true;
            _rbSystem.ForeColor = TextPrimary;
            _rbSystem.Location = new Point(S(12), S(35));
            _rbSystem.CheckedChanged += OnCaptureModeChanged;
            cardSource.Controls.Add(_rbSystem);

            int rbSysW = TextRenderer.MeasureText(_rbSystem.Text, Font).Width + S(28);
            _rbProcess = new RadioButton();
            _rbProcess.Text = "仅录制指定软件（屏蔽微信/系统提示音）";
            _rbProcess.AutoSize = true;
            _rbProcess.ForeColor = TextPrimary;
            _rbProcess.Location = new Point(S(12) + rbSysW + S(10), S(35));
            _rbProcess.CheckedChanged += OnCaptureModeChanged;
            cardSource.Controls.Add(_rbProcess);

            int btnRefreshW = S(64);
            int comboW = contentW - S(24) - btnRefreshW - S(8);
            _cbDevice = CreateComboBox(S(12), S(65), comboW);
            _cbDevice.SelectedIndexChanged += delegate { UpdateDiagnostics(); };
            cardSource.Controls.Add(_cbDevice);

            _cbProcess = CreateComboBox(S(12), S(65), comboW);
            _cbProcess.Visible = false;
            cardSource.Controls.Add(_cbProcess);

            _btnRefresh = CreateFlatButton("刷新", contentW - S(12) - btnRefreshW, S(64), btnRefreshW, S(27), BtnNeutral);
            _btnRefresh.Click += delegate { RefreshDevicesAndProcesses(); UpdateDiagnostics(); };
            cardSource.Controls.Add(_btnRefresh);

            _lblProcessHint = new Label();
            _lblProcessHint.Text = "捕获选定播放设备的全部输出（跟随设备原生采样率，不做重采样）";
            _lblProcessHint.ForeColor = TextMuted;
            _lblProcessHint.Font = new Font("Microsoft YaHei UI", 8f);
            _lblProcessHint.AutoSize = false;
            _lblProcessHint.Size = new Size(contentW - S(24), S(32));
            _lblProcessHint.Location = new Point(S(12), S(98));
            cardSource.Controls.Add(_lblProcessHint);

            y += cardSource.Height + S(10);

            // Card 2: Format & Directory
            Panel cardFormat = CreateCard(pad, y, contentW, S(112));
            Controls.Add(cardFormat);

            cardFormat.Controls.Add(CreateSectionLabel("2. 无损输出格式与保存位置", S(12), S(10)));

            _cbFormat = CreateComboBox(S(12), S(36), contentW - S(24));
            _cbFormat.Items.Add("FLAC 24-bit（无损压缩 · 体积小推荐）");
            _cbFormat.Items.Add("WAV 32-bit Float（WASAPI 原生零转换直出）");
            _cbFormat.Items.Add("WAV 24-bit PCM（无损通用格式）");
            _cbFormat.SelectedIndex = 0;
            cardFormat.Controls.Add(_cbFormat);

            string defaultDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                "LosslessRecordings");

            int btnOpenW = S(70);
            int btnBrowseW = S(62);
            int txtDirW = contentW - S(24) - btnOpenW - btnBrowseW - S(14);

            _txtOutputDir = new TextBox();
            _txtOutputDir.Text = defaultDir;
            _txtOutputDir.ReadOnly = true;
            _txtOutputDir.BackColor = InputBg;
            _txtOutputDir.ForeColor = TextPrimary;
            _txtOutputDir.BorderStyle = BorderStyle.FixedSingle;
            _txtOutputDir.Location = new Point(S(12), S(72));
            _txtOutputDir.Size = new Size(txtDirW, S(25));
            cardFormat.Controls.Add(_txtOutputDir);

            _btnBrowseDir = CreateFlatButton("更改...", S(12) + txtDirW + S(7), S(71), btnBrowseW, S(26), BtnNeutral);
            _btnBrowseDir.Click += OnBrowseDir;
            cardFormat.Controls.Add(_btnBrowseDir);

            _btnOpenDir = CreateFlatButton("打开目录", contentW - S(12) - btnOpenW, S(71), btnOpenW, S(26), BtnNeutral);
            _btnOpenDir.Click += delegate { OpenOutputDirectory(); };
            cardFormat.Controls.Add(_btnOpenDir);

            y += cardFormat.Height + S(10);

            // Card 3: Telemetry & VU Meter
            Panel cardMeter = CreateCard(pad, y, contentW, S(124));
            Controls.Add(cardMeter);

            _lblHealth = new Label();
            _lblHealth.Text = "正在检测无损链路...";
            _lblHealth.ForeColor = AccentGreen;
            _lblHealth.Font = new Font("Microsoft YaHei UI", 8.2f);
            _lblHealth.AutoSize = false;
            _lblHealth.AutoEllipsis = true;
            _lblHealth.Size = new Size(contentW - S(24), S(20));
            _lblHealth.Location = new Point(S(12), S(10));
            cardMeter.Controls.Add(_lblHealth);

            _vuMeter = new StereoMeterControl();
            _vuMeter.Location = new Point(S(12), S(34));
            _vuMeter.Size = new Size(contentW - S(24), S(38));
            cardMeter.Controls.Add(_vuMeter);

            _lblTimer = new Label();
            _lblTimer.Text = "00:00:00";
            _lblTimer.Font = new Font("Consolas", 15f, FontStyle.Bold);
            _lblTimer.ForeColor = TextPrimary;
            _lblTimer.AutoSize = true;
            _lblTimer.Location = new Point(S(12), S(80));
            cardMeter.Controls.Add(_lblTimer);

            Size timerMeasured = TextRenderer.MeasureText("00:00:00", _lblTimer.Font);
            int fileSizeX = S(12) + timerMeasured.Width + S(12);

            _lblFileSize = new Label();
            _lblFileSize.Text = "0.00 MB";
            _lblFileSize.Font = new Font("Consolas", 10f);
            _lblFileSize.ForeColor = TextMuted;
            _lblFileSize.AutoSize = true;
            _lblFileSize.Location = new Point(fileSizeX, S(86));
            cardMeter.Controls.Add(_lblFileSize);

            Size sizeMeasured = TextRenderer.MeasureText("999.99 MB", _lblFileSize.Font);
            int statusLeft = fileSizeX + sizeMeasured.Width + S(8);
            int statusW = Math.Max(S(140), contentW - S(12) - statusLeft);

            _lblStatus = new Label();
            _lblStatus.Text = "就绪 · Ctrl+Shift+R 启停";
            _lblStatus.Font = new Font("Microsoft YaHei UI", 8.2f);
            _lblStatus.ForeColor = TextMuted;
            _lblStatus.TextAlign = ContentAlignment.MiddleRight;
            _lblStatus.AutoSize = false;
            _lblStatus.AutoEllipsis = true;
            _lblStatus.Size = new Size(statusW, S(24));
            _lblStatus.Location = new Point(contentW - S(12) - statusW, S(84));
            cardMeter.Controls.Add(_lblStatus);

            y += cardMeter.Height + S(12);

            // Action Buttons
            int pauseW = S(112);
            int recW = contentW - pauseW - S(10);
            _btnRecord = CreateFlatButton("●  开始无损录音  (Ctrl+Shift+R)", pad, y, recW, S(44), AccentRed);
            _btnRecord.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            _btnRecord.Click += delegate { ToggleRecording(); };
            Controls.Add(_btnRecord);

            _btnPause = CreateFlatButton("暂停", pad + recW + S(10), y, pauseW, S(44), BtnNeutral);
            _btnPause.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            _btnPause.Enabled = false;
            _btnPause.Click += delegate { TogglePause(); };
            Controls.Add(_btnPause);

            y += S(54);

            // Last saved bar
            _pnlLastFile = CreateCard(pad, y, contentW, S(42));
            Controls.Add(_pnlLastFile);

            int playBtnW = S(54);
            int revealBtnW = S(68);
            _btnPlayLast = CreateFlatButton("试听", contentW - S(10) - playBtnW, S(7), playBtnW, S(28), BtnNeutral);
            _btnPlayLast.Font = new Font("Microsoft YaHei UI", 8f);
            _btnPlayLast.Visible = false;
            _btnPlayLast.Click += delegate { PlayLastFile(); };
            _pnlLastFile.Controls.Add(_btnPlayLast);

            _btnRevealLast = CreateFlatButton("定位文件", _btnPlayLast.Left - S(6) - revealBtnW, S(7), revealBtnW, S(28), BtnNeutral);
            _btnRevealLast.Font = new Font("Microsoft YaHei UI", 8f);
            _btnRevealLast.Visible = false;
            _btnRevealLast.Click += delegate { RevealLastFile(); };
            _pnlLastFile.Controls.Add(_btnRevealLast);

            _lblLastFile = new Label();
            _lblLastFile.Text = "提示：点击关闭按钮会缩小到系统托盘，随时可用全局快捷键录音";
            _lblLastFile.ForeColor = TextMuted;
            _lblLastFile.Font = new Font("Microsoft YaHei UI", 8f);
            _lblLastFile.AutoSize = false;
            _lblLastFile.AutoEllipsis = true;
            _lblLastFile.Size = new Size(contentW - S(20), S(22));
            _lblLastFile.Location = new Point(S(10), S(11));
            _pnlLastFile.Controls.Add(_lblLastFile);
        }

        private Panel CreateCard(int x, int y, int w, int h)
        {
            Panel p = new Panel();
            p.BackColor = CardBg;
            p.Location = new Point(x, y);
            p.Size = new Size(w, h);
            p.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(46, 52, 66), 1))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
                }
            };
            return p;
        }

        private Label CreateSectionLabel(string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = TextMuted;
            l.Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
            l.AutoSize = true;
            l.Location = new Point(x, y);
            return l;
        }

        private ComboBox CreateComboBox(int x, int y, int width)
        {
            ComboBox cb = new ComboBox();
            cb.DropDownStyle = ComboBoxStyle.DropDownList;
            cb.FlatStyle = FlatStyle.Flat;
            cb.BackColor = InputBg;
            cb.ForeColor = TextPrimary;
            cb.Location = new Point(x, y);
            cb.Size = new Size(width, 25);
            return cb;
        }

        private Button CreateFlatButton(string text, int x, int y, int w, int h, Color bg)
        {
            Button b = new Button();
            b.Text = text;
            b.BackColor = bg;
            b.ForeColor = TextPrimary;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.Cursor = Cursors.Hand;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            return b;
        }

        private void BuildTray()
        {
            _trayMenu = new ContextMenuStrip();
            _trayMenu.Items.Add("显示 / 隐藏挂件", null, delegate { ToggleWindowVisibility(); });
            _trayMenu.Items.Add(new ToolStripSeparator());

            _trayToggleRecordItem = new ToolStripMenuItem("开始无损录音 (Ctrl+Shift+R)", null, delegate { ToggleRecording(); });
            _trayMenu.Items.Add(_trayToggleRecordItem);

            _trayTogglePauseItem = new ToolStripMenuItem("暂停 / 继续 (Ctrl+Shift+P)", null, delegate { TogglePause(); });
            _trayTogglePauseItem.Enabled = false;
            _trayMenu.Items.Add(_trayTogglePauseItem);

            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add("打开录音文件夹", null, delegate { OpenOutputDirectory(); });
            _trayMenu.Items.Add("退出", null, delegate { ExitApplication(); });

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _iconIdle;
            _trayIcon.Text = "无损内录挂件（Ctrl+Shift+R 录音）";
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = true;
            _trayIcon.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    ToggleWindowVisibility();
                }
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            bool ok1 = WasapiNative.RegisterHotKey(Handle, HOTKEY_RECORD, MOD_CONTROL | MOD_SHIFT, (uint)Keys.R);
            bool ok2 = WasapiNative.RegisterHotKey(Handle, HOTKEY_PAUSE, MOD_CONTROL | MOD_SHIFT, (uint)Keys.P);
            _hotkeysRegistered = ok1 || ok2;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_RECORD)
                {
                    ToggleRecording();
                    return;
                }
                if (id == HOTKEY_PAUSE)
                {
                    TogglePause();
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowRealExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (!_shownTrayTipOnce)
                {
                    _shownTrayTipOnce = true;
                    _trayIcon.ShowBalloonTip(2500, "无损内录已隐藏到托盘", "按 Ctrl+Shift+R 可随时开始/停止无损录音，单击托盘图标重新打开面板。", ToolTipIcon.Info);
                }
                return;
            }

            if (_recorder.IsRecording)
            {
                _recorder.Stop();
            }

            if (_hotkeysRegistered && IsHandleCreated)
            {
                WasapiNative.UnregisterHotKey(Handle, HOTKEY_RECORD);
                WasapiNative.UnregisterHotKey(Handle, HOTKEY_PAUSE);
            }

            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _uiTimer.Stop();
                _uiTimer.Dispose();
                _recorder.Dispose();
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
                if (_trayMenu != null) _trayMenu.Dispose();
                DestroyManagedIcon(_iconIdle);
                DestroyManagedIcon(_iconRecording);
                DestroyManagedIcon(_iconPaused);
            }
            base.Dispose(disposing);
        }

        private void OnCaptureModeChanged(object sender, EventArgs e)
        {
            bool singleApp = _rbProcess.Checked;
            _cbDevice.Visible = !singleApp;
            _cbProcess.Visible = singleApp;
            if (singleApp)
            {
                RefreshProcessesOnly();
                _lblProcessHint.Text = "仅捕获目标进程及其子进程的音频流（建议先播放声音再点“刷新”选 [正在发声] 项）";
            }
            else
            {
                _lblProcessHint.Text = "捕获选定播放设备的全部输出（跟随设备原生采样率，不做重采样）";
            }
            UpdateDiagnostics();
        }

        private void RefreshDevicesAndProcesses()
        {
            string prevDevId = GetSelectedDeviceId();
            _cbDevice.Items.Clear();
            List<AudioDeviceItem> devices = AudioSessionHelper.GetPlaybackDevices();
            int selIdx = 0;
            for (int i = 0; i < devices.Count; i++)
            {
                _cbDevice.Items.Add(devices[i]);
                if (prevDevId != null && string.Equals(devices[i].Id, prevDevId, StringComparison.OrdinalIgnoreCase))
                {
                    selIdx = i;
                }
            }
            if (_cbDevice.Items.Count > 0)
            {
                _cbDevice.SelectedIndex = selIdx;
            }

            RefreshProcessesOnly();
        }

        private void RefreshProcessesOnly()
        {
            uint prevPid = GetSelectedProcessId();
            _cbProcess.Items.Clear();
            List<AudioTargetProcess> procs = AudioSessionHelper.GetCandidateProcesses(GetSelectedDeviceId());
            int selIdx = 0;
            for (int i = 0; i < procs.Count; i++)
            {
                _cbProcess.Items.Add(procs[i]);
                if (prevPid != 0 && procs[i].ProcessId == prevPid)
                {
                    selIdx = i;
                }
            }
            if (_cbProcess.Items.Count > 0)
            {
                _cbProcess.SelectedIndex = selIdx;
            }
        }

        private string GetSelectedDeviceId()
        {
            AudioDeviceItem item = _cbDevice.SelectedItem as AudioDeviceItem;
            return item != null ? item.Id : null;
        }

        private uint GetSelectedProcessId()
        {
            AudioTargetProcess item = _cbProcess.SelectedItem as AudioTargetProcess;
            return item != null ? item.ProcessId : 0u;
        }

        private void UpdateDiagnostics()
        {
            EndpointDiagnostics diag = AudioSessionHelper.GetEndpointDiagnostics(GetSelectedDeviceId());
            string ffmpeg = AudioSessionHelper.FindFfmpegPath();
            string flacNote = (ffmpeg != null) ? "" : " · (未找到FFmpeg，FLAC将回退WAV)";
            if (_rbProcess != null && _rbProcess.Checked)
            {
                string fmtText = (diag.MixFormat != null) ? diag.MixFormat.Summary : "48 kHz · 32-bit Float · 2ch";
                _lblHealth.Text = "● 单应用无损直采（不受主音量衰减）· " + fmtText + flacNote;
                _lblHealth.ForeColor = AccentGreen;
            }
            else
            {
                _lblHealth.Text = "● " + diag.HealthSummary + flacNote;
                _lblHealth.ForeColor = diag.IsOptimal ? AccentGreen : AccentAmber;
            }
        }

        private void ToggleRecording()
        {
            if (_recorder.IsRecording)
            {
                StopRecording();
            }
            else
            {
                StartRecording();
            }
        }

        private void StartRecording()
        {
            try
            {
                CaptureMode mode = _rbProcess.Checked ? CaptureMode.SingleProcess : CaptureMode.SystemDevice;
                uint pid = GetSelectedProcessId();
                if (mode == CaptureMode.SingleProcess && pid == 0)
                {
                    RefreshProcessesOnly();
                    pid = GetSelectedProcessId();
                    if (pid == 0)
                    {
                        MessageBox.Show(this, "未找到可选的应用程序，请先打开播放器并点击“刷新”。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                }

                OutputLosslessFormat fmt = (OutputLosslessFormat)Math.Max(0, _cbFormat.SelectedIndex);
                string dir = _txtOutputDir.Text;

                _vuMeter.Reset();
                _recorder.Start(mode, GetSelectedDeviceId(), pid, fmt, dir, null);
                UpdateUiState();

                RecorderTelemetry tel = _recorder.GetTelemetry();
                if (!string.IsNullOrEmpty(tel.Notice))
                {
                    _lblLastFile.Text = tel.Notice;
                }
                if (!Visible)
                {
                    _trayIcon.ShowBalloonTip(1800, "开始无损录音", Path.GetFileName(tel.OutputPath ?? ""), ToolTipIcon.Info);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法启动无损录音：\r\n" + ex.Message, "录音启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                UpdateUiState();
            }
        }

        private void StopRecording()
        {
            try
            {
                string saved = _recorder.Stop();
                if (!string.IsNullOrEmpty(saved) && File.Exists(saved))
                {
                    _lastSavedPath = saved;
                    ShowLastSavedFile(saved);
                    if (!Visible)
                    {
                        _trayIcon.ShowBalloonTip(2500, "无损录音已保存", Path.GetFileName(saved), ToolTipIcon.Info);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "停止保存时发生错误：\r\n" + ex.Message, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _vuMeter.Reset();
                UpdateUiState();
                UpdateDiagnostics();
            }
        }

        private void TogglePause()
        {
            if (!_recorder.IsRecording) return;
            _recorder.TogglePause();
            UpdateUiState();
        }

        private void OnRecordingError(Exception ex)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    UpdateUiState();
                    MessageBox.Show(this, "录音过程中出现异常：\r\n" + ex.Message, "录音异常", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }));
            }
            catch
            {
            }
        }

        private void OnRecordingStopped(string savedPath)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (!string.IsNullOrEmpty(savedPath) && File.Exists(savedPath))
                    {
                        _lastSavedPath = savedPath;
                        ShowLastSavedFile(savedPath);
                    }
                    UpdateUiState();
                }));
            }
            catch
            {
            }
        }

        private void OnUiTimerTick(object sender, EventArgs e)
        {
            if (!_recorder.IsRecording) return;

            RecorderTelemetry t = _recorder.GetTelemetry();
            _vuMeter.UpdateLevels(t.PeakLeft, t.PeakRight, t.Clipped);
            _lblTimer.Text = string.Format("{0:00}:{1:00}:{2:00}", (int)t.Duration.TotalHours, t.Duration.Minutes, t.Duration.Seconds);
            _lblFileSize.Text = string.Format("{0:0.00} MB", t.BytesWritten / (1024.0 * 1024.0));
            int minSizeX = _lblTimer.Right + S(12);
            if (_lblFileSize.Left != minSizeX)
            {
                _lblFileSize.Left = minSizeX;
            }
            if (t.ActiveFormat != null)
            {
                _lblHealth.Text = "● 正在直采：" + t.ActiveFormat.Summary + (_rbProcess.Checked ? " · 单应用隔离" : " · 整机环回");
                _lblHealth.ForeColor = AccentRed;
            }
        }

        private void UpdateUiState()
        {
            bool rec = _recorder.IsRecording;
            bool paused = _recorder.IsPaused;

            _rbSystem.Enabled = !rec;
            _rbProcess.Enabled = !rec;
            _cbDevice.Enabled = !rec;
            _cbProcess.Enabled = !rec;
            _btnRefresh.Enabled = !rec;
            _cbFormat.Enabled = !rec;
            _btnBrowseDir.Enabled = !rec;

            if (rec)
            {
                _btnRecord.Text = "■  停止并保存  (Ctrl+Shift+R)";
                _btnRecord.BackColor = Color.FromArgb(196, 49, 56);
                _btnPause.Enabled = true;
                _btnPause.Text = paused ? "▶ 继续" : "⏸ 暂停";
                _btnPause.BackColor = paused ? AccentAmber : BtnNeutral;
                _btnPause.ForeColor = paused ? Color.Black : TextPrimary;

                _lblStatus.Text = paused ? "已暂停 · Ctrl+Shift+P 继续" : "● 无损录制中...";
                _lblStatus.ForeColor = paused ? AccentAmber : AccentRed;

                _trayIcon.Icon = paused ? _iconPaused : _iconRecording;
                _trayIcon.Text = paused ? "无损内录挂件（已暂停）" : "无损内录挂件（正在无损录制...）";
                _trayToggleRecordItem.Text = "停止并保存录音 (Ctrl+Shift+R)";
                _trayTogglePauseItem.Enabled = true;
                _trayTogglePauseItem.Text = paused ? "继续录音 (Ctrl+Shift+P)" : "暂停录音 (Ctrl+Shift+P)";
            }
            else
            {
                _btnRecord.Text = "●  开始无损录音  (Ctrl+Shift+R)";
                _btnRecord.BackColor = AccentRed;
                _btnPause.Enabled = false;
                _btnPause.Text = "⏸ 暂停";
                _btnPause.BackColor = BtnNeutral;
                _btnPause.ForeColor = TextPrimary;

                _lblStatus.Text = "就绪 · Ctrl+Shift+R 启停";
                _lblStatus.ForeColor = TextMuted;

                _trayIcon.Icon = _iconIdle;
                _trayIcon.Text = "无损内录挂件（Ctrl+Shift+R 录音）";
                _trayToggleRecordItem.Text = "开始无损录音 (Ctrl+Shift+R)";
                _trayTogglePauseItem.Enabled = false;
            }
        }

        private void ShowLastSavedFile(string path)
        {
            long len = 0;
            try { len = new FileInfo(path).Length; } catch { }
            _lblLastFile.Width = Math.Max(S(120), _btnRevealLast.Left - _lblLastFile.Left - S(8));
            _lblLastFile.Text = string.Format("已保存：{0} ({1:0.00} MB)", Path.GetFileName(path), len / (1024.0 * 1024.0));
            _lblLastFile.ForeColor = AccentGreen;
            _btnRevealLast.Visible = true;
            _btnPlayLast.Visible = true;
        }

        private void OnBrowseDir(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择无损录音保存目录";
                dlg.SelectedPath = _txtOutputDir.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                {
                    _txtOutputDir.Text = dlg.SelectedPath;
                }
            }
        }

        private void OpenOutputDirectory()
        {
            try
            {
                string dir = _txtOutputDir.Text;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch
            {
            }
        }

        private void RevealLastFile()
        {
            if (string.IsNullOrEmpty(_lastSavedPath) || !File.Exists(_lastSavedPath)) return;
            try
            {
                Process.Start("explorer.exe", "/select,\"" + _lastSavedPath + "\"");
            }
            catch
            {
            }
        }

        private void PlayLastFile()
        {
            if (string.IsNullOrEmpty(_lastSavedPath) || !File.Exists(_lastSavedPath)) return;
            try
            {
                Process.Start(new ProcessStartInfo(_lastSavedPath) { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private void ToggleWindowVisibility()
        {
            if (Visible && WindowState != FormWindowState.Minimized)
            {
                Hide();
            }
            else
            {
                Show();
                WindowState = FormWindowState.Normal;
                Activate();
                if (!_recorder.IsRecording)
                {
                    RefreshDevicesAndProcesses();
                    UpdateDiagnostics();
                }
            }
        }

        private void ExitApplication()
        {
            _allowRealExit = true;
            Close();
        }

        private static Icon CreateTrayIcon(Color ringColor, bool recordingDot, bool pauseBars)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (SolidBrush bg = new SolidBrush(Color.FromArgb(24, 28, 36)))
                {
                    g.FillEllipse(bg, 1, 1, 30, 30);
                }
                using (Pen ring = new Pen(ringColor, 3.2f))
                {
                    g.DrawEllipse(ring, 3, 3, 26, 26);
                }

                if (recordingDot)
                {
                    using (SolidBrush dot = new SolidBrush(Color.FromArgb(255, 92, 96)))
                    {
                        g.FillEllipse(dot, 10, 10, 12, 12);
                    }
                }
                else if (pauseBars)
                {
                    using (SolidBrush bar = new SolidBrush(Color.FromArgb(255, 200, 80)))
                    {
                        g.FillRectangle(bar, 10, 10, 4, 12);
                        g.FillRectangle(bar, 18, 10, 4, 12);
                    }
                }
                else
                {
                    // Clean minimal audio waveform bars
                    using (SolidBrush bar = new SolidBrush(ringColor))
                    {
                        g.FillRectangle(bar, 9, 13, 3, 6);
                        g.FillRectangle(bar, 14, 9, 4, 14);
                        g.FillRectangle(bar, 20, 12, 3, 8);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    WasapiNative.DestroyIcon(hIcon);
                }
            }
        }

        private static void DestroyManagedIcon(Icon icon)
        {
            if (icon != null)
            {
                try { icon.Dispose(); } catch { }
            }
        }
    }
}
