using System;
using System.Drawing;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using NetSwitchTray.Models;
using NetSwitchTray.Services;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace NetSwitchTray.UI
{
    internal sealed partial class MainForm : Form
    {
        private const int PageConsole = 0;
        private const int PageApps = 1;
        private const int PageLogs = 2;
        private const int PageSettings = 3;

        private readonly SwitchCoordinator _coordinator;
        private readonly DailyScheduleService _scheduleService;
        private readonly DailyScheduleService _scheduleService2;
        private readonly FailoverGuardService _failoverGuard;
        private readonly GlobalHotkeyManager _hotkeyManager;
        private readonly AppSettings _settings;
        private readonly RollingFileLogger _logger;
        private readonly IpHelperNetworkMonitor _ipHelperMonitor;
        private readonly TrayController _tray;
        private readonly bool _startHiddenInTray;
        private readonly float _dpiScale;

        private bool _isInitialized;
        private bool _servicesStarted;
        private bool _allowFirstShow;
        private bool _allowExit;
        private bool _cleanedUp;
        private int _refreshInFlight;
        private int _probeInFlight;
        private int _currentPageIndex;
        private string _lastProbedPublicIp = string.Empty;

        private ManagedIconHandle _windowIconHandle;
        private NetworkMode? _lastWindowIconMode;
        private int _lastWindowIconDefaultSlot;
        private OperatorLogoKind _slot1Logo;
        private OperatorLogoKind _slot2Logo;

        private readonly int _margin;
        private readonly int _contentW;

        // 方案 1：一体化无边框深色顶栏
        private readonly Panel _titleBarPanel;
        private readonly PictureBox _headerIconBox;
        private readonly Label _titleLabel;
        private readonly DarkPillLabel _modePillLabel;
        private readonly DarkSmallButton _refreshButton;
        private readonly DarkSmallButton _minimizeButton;
        private readonly DarkSmallButton _closeButton;

        // 一级 4 标签分段切换导航
        private readonly SegmentedNavBar _navBar;

        // 固定高度的 4 个内嵌页面（零二级弹窗）
        private readonly Panel _consolePage;
        private readonly AppConnectionsPage _appConnectionsPage;
        private readonly LogViewerPage _logViewerPage;
        private readonly SettingsPage _settingsPage;

        // 控制台页内部控件
        private readonly UnifiedAdapterCard _slot1Card;
        private readonly UnifiedAdapterCard _slot2Card;
        private readonly DarkIpStatusStrip _ipStrip;
        private readonly Label _autoSectionLabel;
        private readonly Label _autoHintLabel;
        private readonly DarkQuickTile _autoStartTile;
        private readonly DarkQuickTile _scheduleTile;
        private readonly DarkQuickTile _failoverTile;
        private readonly DarkQuickTile _hotkeyTile;

        // 底部动态告警/切换进度条（仅切换中/暂停/异常时展开）
        private readonly DarkCardPanel _alertBar;
        private readonly Label _alertTitle;
        private readonly Label _alertDetail;
        private readonly DarkSmallButton _resumePauseButton;
        private readonly DarkSmallButton _dismissAlertButton;

        // 极简底部栏 + 轻提示 Toast
        private readonly Label _footerHintLabel;
        private readonly Label _footerRightLabel;
        private readonly DarkToastOverlay _toastOverlay;
        private int _toastSeq;

        private readonly ToolTip _toolTip;
        private readonly WinFormsTimer _fallbackRefreshTimer;
        private readonly WinFormsTimer _scheduleTimer;
        private readonly WinFormsTimer _networkChangeDebounceTimer;
        private readonly WinFormsTimer _trafficTimer;

        private bool _hasTrafficSample;
        private DateTime _lastTrafficSampleUtc;
        private long _lastSlot1Rx;
        private long _lastSlot1Tx;
        private long _lastSlot2Rx;
        private long _lastSlot2Tx;

        private bool _stickyAlertActive;
        private string _stickyAlertTitle = string.Empty;
        private string _stickyAlertDetail = string.Empty;
        private Color _stickyAlertBg = DarkTheme.BannerErrorBg;
        private Color _stickyAlertBorder = DarkTheme.Danger;
        private Color _stickyAlertTitleColor = DarkTheme.Danger;

        public MainForm(
            SwitchCoordinator coordinator,
            DailyScheduleService scheduleService,
            AppSettings settings,
            RollingFileLogger logger,
            bool startHiddenInTray)
        {
            _coordinator = coordinator;
            _scheduleService = scheduleService;
            _settings = settings;
            _logger = logger;
            _startHiddenInTray = startHiddenInTray;

            _scheduleService2 = new DailyScheduleService(
                _settings.DailySwitch2Enabled,
                null,
                _settings.DailySwitch2Hour,
                _settings.DailySwitch2Minute);
            _failoverGuard = new FailoverGuardService(
                _settings.FailoverGuardEnabled,
                () => _coordinator.LatestSnapshot,
                () => _coordinator.IsBusy || _coordinator.PauseState.IsPaused);
            _hotkeyManager = new GlobalHotkeyManager();

            AutoScaleMode = AutoScaleMode.None;
            _dpiScale = DetectDpiScale();

            Text = "双线网卡切换";
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(492), S(434));
            BackColor = DarkTheme.WindowBg;
            ForeColor = DarkTheme.TextPrimary;
            Font = DarkTheme.CreateFont(9f);
            DoubleBuffered = true;
            ShowInTaskbar = !startHiddenInTray;

            _margin = S(20);
            _contentW = ClientSize.Width - _margin * 2;
            int colGap = S(12);
            int halfW = (_contentW - colGap) / 2;

            _toolTip = new ToolTip { InitialDelay = 320, ReshowDelay = 150, AutoPopDelay = 7000 };

            // === 1. 一体化无边框深色顶栏 ===
            int titleBarH = S(44);
            Color titleBarBg = Color.FromArgb(20, 22, 27);
            _titleBarPanel = new Panel
            {
                Location = new Point(0, 0),
                Size = new Size(ClientSize.Width, titleBarH),
                BackColor = titleBarBg
            };
            _titleBarPanel.MouseDown += OnTitleBarMouseDown;

            var titleDivider = new Panel
            {
                Location = new Point(0, titleBarH - 1),
                Size = new Size(ClientSize.Width, 1),
                BackColor = Color.FromArgb(38, 42, 52)
            };

            int iconSz = S(22);
            _headerIconBox = new PictureBox
            {
                Location = new Point(_margin, (titleBarH - iconSz) / 2),
                Size = new Size(iconSz, iconSz),
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.Transparent,
                Image = TrayIconRenderer.RenderLogoBitmap(OperatorLogoKind.Dual, 64)
            };
            _headerIconBox.MouseDown += OnTitleBarMouseDown;

            Font titleFont = DarkTheme.CreateFont(10.6f, FontStyle.Bold);
            Size titleMeasure = TextRenderer.MeasureText("双线网卡切换", titleFont, Size.Empty, TextFormatFlags.NoPadding);
            _titleLabel = new Label
            {
                Text = "双线网卡切换",
                Location = new Point(_margin + iconSz + S(8), (titleBarH - titleMeasure.Height) / 2),
                Size = new Size(titleMeasure.Width + S(4), titleMeasure.Height + S(2)),
                Font = titleFont,
                ForeColor = DarkTheme.TextPrimary,
                BackColor = Color.Transparent
            };
            _titleLabel.MouseDown += OnTitleBarMouseDown;

            int winBtnW = S(28);
            int winBtnH = S(26);
            int winBtnY = (titleBarH - winBtnH) / 2;

            _closeButton = new DarkSmallButton("×", titleBarBg, Color.FromArgb(196, 43, 28), DarkTheme.TextSecondary, Color.Transparent)
            {
                Location = new Point(ClientSize.Width - S(12) - winBtnW, winBtnY),
                Size = new Size(winBtnW, winBtnH),
                HoverFgColor = Color.White
            };
            _closeButton.Click += (s, e) => HideToTray();
            _toolTip.SetToolTip(_closeButton, "关闭到系统托盘");

            _minimizeButton = new DarkSmallButton("—", titleBarBg, DarkTheme.ControlHoverBg, DarkTheme.TextSecondary, Color.Transparent)
            {
                Location = new Point(_closeButton.Left - S(4) - winBtnW, winBtnY),
                Size = new Size(winBtnW, winBtnH),
                HoverFgColor = Color.White
            };
            _minimizeButton.Click += (s, e) => HideToTray();
            _toolTip.SetToolTip(_minimizeButton, "最小化到系统托盘");

            var titleSep = new Panel
            {
                Location = new Point(_minimizeButton.Left - S(8), (titleBarH - S(14)) / 2),
                Size = new Size(1, S(14)),
                BackColor = Color.FromArgb(46, 51, 62)
            };

            int refreshW = S(28);
            int refreshH = S(26);
            _refreshButton = new DarkSmallButton("↻", DarkTheme.CardBg, DarkTheme.ControlHoverBg, DarkTheme.TextSecondary, DarkTheme.BorderSubtle)
            {
                Location = new Point(titleSep.Left - S(8) - refreshW, (titleBarH - refreshH) / 2),
                Size = new Size(refreshW, refreshH),
                HoverFgColor = Color.White
            };
            _refreshButton.Click += async (s, e) => await RefreshLiveStateAsync(forceDeepCheck: true);
            _toolTip.SetToolTip(_refreshButton, "刷新网卡实时状态");

            int modePillW = S(126);
            int modePillH = S(24);
            _modePillLabel = new DarkPillLabel("检测中...", 8.0f, FontStyle.Bold, DarkTheme.TextSecondary, DarkTheme.CardBg, DarkTheme.BorderSubtle)
            {
                Location = new Point(_refreshButton.Left - S(6) - modePillW, (titleBarH - modePillH) / 2),
                Size = new Size(modePillW, modePillH)
            };
            _modePillLabel.MouseDown += OnTitleBarMouseDown;

            _titleBarPanel.Controls.AddRange(new Control[]
            {
                _headerIconBox, _titleLabel, _modePillLabel, _refreshButton,
                titleSep, _minimizeButton, _closeButton, titleDivider
            });

            // === 2. 一级 4 标签分段切换条 ===
            _navBar = new SegmentedNavBar(new[] { "控制台", "应用走线", "日志", "设置" }, _dpiScale)
            {
                Location = new Point(_margin, titleBarH + S(10)),
                Size = new Size(_contentW, S(32))
            };
            _navBar.SelectedIndexChanged += SwitchToPage;

            // === 3. 固定尺寸的 4 个内嵌页面 ===
            int pageTop = _navBar.Bottom + S(12);
            int pageH = S(304);
            var pageSize = new Size(_contentW, pageH);
            var pageLoc = new Point(_margin, pageTop);

            // --- Page 0：控制台 ---
            _consolePage = new Panel
            {
                Location = pageLoc,
                Size = pageSize,
                BackColor = DarkTheme.WindowBg
            };

            _slot1Logo = TrayIconRenderer.ResolveOperatorLogo(_settings.Slot1AdapterName, OperatorLogoKind.Telecom);
            _slot2Logo = TrayIconRenderer.ResolveOperatorLogo(_settings.Slot2AdapterName, OperatorLogoKind.Mobile);
            Color slot1Accent = TrayIconRenderer.ResolveAccentColor(_slot1Logo);
            Color slot2Accent = TrayIconRenderer.ResolveAccentColor(_slot2Logo);

            int cardH = S(106);
            _slot1Card = new UnifiedAdapterCard(_slot1Logo, slot1Accent, _dpiScale)
            {
                Location = new Point(0, 0),
                Size = new Size(halfW, cardH)
            };
            _slot2Card = new UnifiedAdapterCard(_slot2Logo, slot2Accent, _dpiScale)
            {
                Location = new Point(halfW + colGap, 0),
                Size = new Size(halfW, cardH)
            };
            _slot1Card.ToggleClicked += () => { Task t = HandleCardToggleClickedAsync(1); };
            _slot2Card.ToggleClicked += () => { Task t = HandleCardToggleClickedAsync(2); };
            _slot1Card.PrimaryActionClicked += () => { Task t = HandleCardPrimaryActionClickedAsync(1); };
            _slot2Card.PrimaryActionClicked += () => { Task t = HandleCardPrimaryActionClickedAsync(2); };

            _ipStrip = new DarkIpStatusStrip(_dpiScale)
            {
                Location = new Point(0, cardH + S(10)),
                Size = new Size(_contentW, S(34))
            };
            _ipStrip.ProbeClicked += () => { Task t = TriggerPublicIpProbeAsync(); };
            _ipStrip.CopyIpClicked += CopyProbedPublicIpToClipboard;
            _toolTip.SetToolTip(_ipStrip, "点击右侧「查出口」探测当前公网 IPv4 与延迟（平时零流量）；测出后点击文字可复制 IP");

            int tilesSectionTop = _ipStrip.Bottom + S(12);
            _autoSectionLabel = new Label
            {
                Text = "快捷自动化",
                Location = new Point(0, tilesSectionTop),
                Size = new Size(S(130), S(20)),
                Font = DarkTheme.CreateFont(8.8f, FontStyle.Bold),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleLeft
            };

            _autoHintLabel = new Label
            {
                Text = "点击磁贴开关 · 点 ⚙ 跳转设置",
                Location = new Point(_contentW - S(210), tilesSectionTop),
                Size = new Size(S(210), S(20)),
                Font = DarkTheme.CreateFont(7.6f),
                ForeColor = DarkTheme.TextMuted,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleRight
            };

            int tileRow1Top = tilesSectionTop + S(24);
            int tileH = S(54);
            int tileRowGap = S(10);
            int tileRow2Top = tileRow1Top + tileH + tileRowGap;

            _autoStartTile = new DarkQuickTile("免 UAC 自启", "计划任务静默收托盘", Color.FromArgb(41, 152, 255), _dpiScale, false)
            {
                Location = new Point(0, tileRow1Top),
                Size = new Size(halfW, tileH)
            };
            _autoStartTile.TileClicked += OnAutoStartTileClicked;

            _scheduleTile = new DarkQuickTile("定时切换", "未开启 · 点 ⚙ 配置", Color.FromArgb(30, 232, 122), _dpiScale, true)
            {
                Location = new Point(halfW + colGap, tileRow1Top),
                Size = new Size(halfW, tileH)
            };
            _scheduleTile.TileClicked += OnScheduleTileClicked;
            _scheduleTile.SettingsClicked += () => _navBar.SelectedIndex = PageSettings;

            _failoverTile = new DarkQuickTile("断网守护", "已关闭 · 双启用生效", Color.FromArgb(30, 232, 122), _dpiScale, false)
            {
                Location = new Point(0, tileRow2Top),
                Size = new Size(halfW, tileH)
            };
            _failoverTile.TileClicked += OnFailoverTileClicked;

            _hotkeyTile = new DarkQuickTile("全局热键", "Ctrl+Alt+S · 已关闭", Color.FromArgb(41, 152, 255), _dpiScale, true)
            {
                Location = new Point(halfW + colGap, tileRow2Top),
                Size = new Size(halfW, tileH)
            };
            _hotkeyTile.TileClicked += OnHotkeyTileClicked;
            _hotkeyTile.SettingsClicked += () => _navBar.SelectedIndex = PageSettings;

            _consolePage.Controls.AddRange(new Control[]
            {
                _slot1Card, _slot2Card, _ipStrip,
                _autoSectionLabel, _autoHintLabel,
                _autoStartTile, _scheduleTile, _failoverTile, _hotkeyTile
            });

            // --- Page 1：应用走线 ---
            _appConnectionsPage = new AppConnectionsPage(_settings, () => _coordinator.LatestSnapshot, _logger, _dpiScale, pageSize)
            {
                Location = pageLoc,
                Visible = false
            };
            _appConnectionsPage.ToastRequested += (msg, glyph, accent, fill) => ShowToast(msg, glyph, accent, fill);

            // --- Page 2：日志 ---
            _logViewerPage = new LogViewerPage(_logger, _dpiScale, pageSize)
            {
                Location = pageLoc,
                Visible = false
            };
            _logViewerPage.ToastRequested += (msg, glyph, accent, fill) => ShowToast(msg, glyph, accent, fill);

            // --- Page 3：设置 ---
            _settingsPage = new SettingsPage(_coordinator, _settings, _scheduleService, _scheduleService2, _dpiScale, pageSize)
            {
                Location = pageLoc,
                Visible = false
            };
            _settingsPage.AdaptersApplied += ApplyNewAdapterConfiguration;
            _settingsPage.SchedulesChanged += () => RefreshScheduleTile();
            _settingsPage.HotkeyRecordingStateChanged += OnInlineHotkeyRecordingChanged;
            _settingsPage.HotkeyUpdated += OnInlineHotkeyUpdated;
            _settingsPage.ToastRequested += (msg, glyph, accent, fill) => ShowToast(msg, glyph, accent, fill);

            // === 4. 底部动态告警/切换进度条 ===
            int alertH = S(54);
            _alertBar = new DarkCardPanel
            {
                Size = new Size(_contentW, alertH),
                CornerRadius = 10f,
                FillColor = DarkTheme.BannerInfoBg,
                BorderColor = DarkTheme.DualAccent,
                Visible = false
            };

            int resumeBtnW = S(80);
            int dismissBtnW = S(26);
            int alertBtnH = S(26);
            _alertTitle = new Label
            {
                Location = new Point(S(12), S(8)),
                Size = new Size(_contentW - S(26), S(18)),
                Font = DarkTheme.CreateFont(8.8f, FontStyle.Bold),
                ForeColor = DarkTheme.TextPrimary,
                BackColor = Color.Transparent,
                AutoEllipsis = true
            };
            _alertDetail = new Label
            {
                Location = new Point(S(12), S(28)),
                Size = new Size(_contentW - S(26), S(18)),
                Font = DarkTheme.CreateFont(8.0f),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = Color.Transparent,
                AutoEllipsis = true
            };
            _resumePauseButton = new DarkSmallButton("重新检测", Color.FromArgb(72, 50, 20), Color.FromArgb(95, 66, 26), DarkTheme.Warning, DarkTheme.Warning)
            {
                Location = new Point(_contentW - S(12) - resumeBtnW, (alertH - alertBtnH) / 2),
                Size = new Size(resumeBtnW, alertBtnH),
                Visible = false
            };
            _resumePauseButton.Click += async (s, e) => await HandleResumePauseClickedAsync();

            _dismissAlertButton = new DarkSmallButton("×", Color.Transparent, DarkTheme.ControlHoverBg, DarkTheme.TextSecondary, DarkTheme.BorderSubtle)
            {
                Location = new Point(_contentW - S(10) - dismissBtnW, (alertH - alertBtnH) / 2),
                Size = new Size(dismissBtnW, alertBtnH),
                Visible = false
            };
            _dismissAlertButton.Click += (s, e) =>
            {
                _stickyAlertActive = false;
                UpdateAlertBarVisibility(_coordinator.CurrentProgress, _coordinator.PauseState);
            };
            _alertBar.Controls.AddRange(new Control[] { _alertTitle, _alertDetail, _resumePauseButton, _dismissAlertButton });

            // === 5. 极简底部栏 + Toast 浮层 ===
            int footerH = S(22);
            _footerHintLabel = new Label
            {
                Text = "中键托盘秒切 · Esc收托盘",
                Size = new Size(_contentW / 2, footerH),
                TextAlign = ContentAlignment.MiddleLeft,
                Font = DarkTheme.CreateFont(7.7f),
                ForeColor = DarkTheme.TextMuted
            };
            _footerRightLabel = new Label
            {
                Text = "事件驱动 · 单窗零弹窗",
                Size = new Size(_contentW / 2, footerH),
                TextAlign = ContentAlignment.MiddleRight,
                Font = DarkTheme.CreateFont(7.7f),
                ForeColor = DarkTheme.TextMuted
            };

            _toastOverlay = new DarkToastOverlay();
            _toastOverlay.Click += (s, e) => HideToast();

            Controls.AddRange(new Control[]
            {
                _titleBarPanel,
                _navBar,
                _consolePage,
                _appConnectionsPage,
                _logViewerPage,
                _settingsPage,
                _alertBar,
                _footerHintLabel,
                _footerRightLabel,
                _toastOverlay
            });

            RefreshAllQuickTiles();
            ReflowLayout();
            RestoreSavedWindowPosition();

            // === 6. 托盘 & 后台服务绑定 ===
            _tray = new TrayController(_dpiScale, _settings.Slot1AdapterName, _settings.Slot2AdapterName);
            _tray.SwitchRequested += action => PostToUi(() => { Task t = TriggerSwitchAsync(action, false); });
            _tray.MetricDefaultRequested += toSlot2 => PostToUi(() => { Task t = TriggerMetricDefaultSwitchAsync(toSlot2); });
            _tray.QuickToggleRequested += () => PostToUi(() => { Task t = HandleQuickToggleAsync("托盘中键"); });
            _tray.OpenMainWindowRequested += () => PostToUi(() => ShowFromTrayOnPage(PageConsole));
            _tray.OpenAppConnectionsRequested += () => PostToUi(() => ShowFromTrayOnPage(PageApps));
            _tray.OpenAdapterSettingsRequested += () => PostToUi(() => ShowFromTrayOnPage(PageSettings));
            _tray.OpenLogViewerRequested += () => PostToUi(() => ShowFromTrayOnPage(PageLogs));
            _tray.ExitRequested += () => PostToUi(ExitApplication);
            _tray.MenuOpeningRequested += () => PostToUi(() => { Task t = RefreshLiveStateAsync(forceDeepCheck: false); });

            _failoverGuard.ActivityLogged += msg => _logger.Info(msg);
            _failoverGuard.StatusChanged += status => PostToUi(RefreshFailoverTile);
            _failoverGuard.FailoverTriggered += (toSlot2, reason) => PostToUi(() => { Task t = HandleFailoverTriggeredAsync(toSlot2, reason); });
            _hotkeyManager.HotkeyPressed += () => PostToUi(() => { Task t = HandleQuickToggleAsync("热键 " + _hotkeyManager.DisplayShortcut); });

            _coordinator.SnapshotUpdated += snap => PostToUi(() => ApplyUiState(snap, _coordinator.CurrentProgress, _coordinator.PauseState));
            _coordinator.ProgressChanged += prog => PostToUi(() => ApplyUiState(_coordinator.LatestSnapshot, prog, _coordinator.PauseState));
            _coordinator.PauseStateChanged += pause => PostToUi(() => ApplyUiState(_coordinator.LatestSnapshot, _coordinator.CurrentProgress, pause));
            _coordinator.ActivityLogged += msg => _logger.Info(msg);

            _ipHelperMonitor = new IpHelperNetworkMonitor();
            _ipHelperMonitor.NetworkChanged += reason => PostToUi(ScheduleDebouncedRefresh);

            _fallbackRefreshTimer = new WinFormsTimer { Interval = 30000 };
            _fallbackRefreshTimer.Tick += async (s, e) =>
            {
                if (!_coordinator.IsBusy) await RefreshLiveStateAsync(forceDeepCheck: false);
            };

            _scheduleTimer = new WinFormsTimer { Interval = 1000 };
            _scheduleTimer.Tick += OnScheduleTimerTick;

            _networkChangeDebounceTimer = new WinFormsTimer { Interval = 350 };
            _networkChangeDebounceTimer.Tick += async (s, e) =>
            {
                _networkChangeDebounceTimer.Stop();
                if (!_coordinator.IsBusy) await RefreshLiveStateAsync(forceDeepCheck: false);
            };

            _trafficTimer = new WinFormsTimer { Interval = 1000 };
            _trafficTimer.Tick += (s, e) => SampleLiveTrafficSpeeds();

            NetworkChange.NetworkAvailabilityChanged += OnSystemNetworkChanged;
            NetworkChange.NetworkAddressChanged += OnSystemNetworkChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            _isInitialized = true;
            UpdateWindowIcon(NetworkMode.BothEnabled);
            if (IsHandleCreated) EnsureBackgroundServicesStarted();
        }

        private void SwitchToPage(int pageIndex)
        {
            if (pageIndex < PageConsole || pageIndex > PageSettings) pageIndex = PageConsole;
            _currentPageIndex = pageIndex;
            _navBar.SetSelectedSilent(pageIndex);

            _appConnectionsPage.DeactivatePage();
            _settingsPage.DeactivatePage();
            _trafficTimer.Stop();
            _hasTrafficSample = false;

            _consolePage.Visible = pageIndex == PageConsole;
            _appConnectionsPage.Visible = pageIndex == PageApps;
            _logViewerPage.Visible = pageIndex == PageLogs;
            _settingsPage.Visible = pageIndex == PageSettings;

            if (!Visible) return;

            if (pageIndex == PageConsole)
            {
                SampleLiveTrafficSpeeds();
                _trafficTimer.Start();
            }
            else if (pageIndex == PageApps)
            {
                _appConnectionsPage.ActivatePage();
            }
            else if (pageIndex == PageLogs)
            {
                _logViewerPage.ActivatePage();
            }
            else if (pageIndex == PageSettings)
            {
                _settingsPage.ActivatePage();
            }
        }

        private void OnTitleBarMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.BeginWindowDrag(Handle);
                SaveCurrentWindowPosition();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_currentPageIndex == PageSettings && _settingsPage.HandleHotkeyCaptureKey(keyData))
            {
                return true;
            }

            if (keyData == Keys.Escape)
            {
                HideToTray();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!_isInitialized || _cleanedUp) return;

            if (Visible)
            {
                SwitchToPage(_currentPageIndex);
            }
            else
            {
                _trafficTimer.Stop();
                _hasTrafficSample = false;
                _appConnectionsPage.DeactivatePage();
                _settingsPage.DeactivatePage();
            }
        }

        private void ReflowLayout()
        {
            int y = _consolePage.Bottom;

            if (_alertBar.Visible)
            {
                y += S(10);
                _alertBar.Location = new Point(_margin, y);
                y += _alertBar.Height;
            }

            y += S(10);
            _footerHintLabel.Location = new Point(_margin, y);
            _footerRightLabel.Location = new Point(ClientSize.Width - _margin - _footerRightLabel.Width, y);

            int targetClientH = y + _footerHintLabel.Height + S(12);
            if (ClientSize.Height != targetClientH)
            {
                ClientSize = new Size(ClientSize.Width, targetClientH);
            }

            PositionToastOverlay();
        }

        private void PositionToastOverlay()
        {
            if (!_toastOverlay.Visible) return;
            int x = (ClientSize.Width - _toastOverlay.Width) / 2;
            int y = _footerHintLabel.Top + (_footerHintLabel.Height - _toastOverlay.Height) / 2;
            _toastOverlay.Location = new Point(Math.Max(_margin, x), Math.Max(_consolePage.Bottom + S(2), y));
            _toastOverlay.BringToFront();
        }

        private void ShowToast(string message, string glyph, Color accentColor, Color fillColor)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            int seq = Interlocked.Increment(ref _toastSeq);

            _toastOverlay.Configure(message, glyph, accentColor, fillColor, _contentW, _dpiScale);
            _footerHintLabel.Visible = false;
            _footerRightLabel.Visible = false;
            _toastOverlay.Visible = true;
            PositionToastOverlay();

            Task dismissTask = Task.Delay(3000).ContinueWith(t =>
            {
                if (Interlocked.CompareExchange(ref _toastSeq, 0, 0) != seq) return;
                PostToUi(() =>
                {
                    if (Interlocked.CompareExchange(ref _toastSeq, 0, 0) == seq)
                    {
                        HideToast();
                    }
                });
            }, TaskScheduler.Default);
            GC.KeepAlive(dismissTask);
        }

        private void HideToast()
        {
            Interlocked.Increment(ref _toastSeq);
            if (_toastOverlay.Visible) _toastOverlay.Visible = false;
            _footerHintLabel.Visible = true;
            _footerRightLabel.Visible = true;
        }

        private void ApplyNewAdapterConfiguration(string slot1Name, string slot2Name)
        {
            _settings.Slot1AdapterName = slot1Name;
            _settings.Slot2AdapterName = slot2Name;
            SettingsStore.Save(_settings);

            _coordinator.UpdateAdapterNames(_settings.Slot1AdapterName, _settings.Slot2AdapterName);
            _tray.UpdateAdapterNames(_settings.Slot1AdapterName, _settings.Slot2AdapterName);

            _slot1Logo = TrayIconRenderer.ResolveOperatorLogo(_settings.Slot1AdapterName, OperatorLogoKind.Telecom);
            _slot2Logo = TrayIconRenderer.ResolveOperatorLogo(_settings.Slot2AdapterName, OperatorLogoKind.Mobile);
            _slot1Card.UpdateAppearance(_slot1Logo, TrayIconRenderer.ResolveAccentColor(_slot1Logo));
            _slot2Card.UpdateAppearance(_slot2Logo, TrayIconRenderer.ResolveAccentColor(_slot2Logo));
            _appConnectionsPage.RefreshAdapterBranding();
            _lastWindowIconMode = null;

            RefreshScheduleTile();
            ShowToast(
                string.Format("已更新受管网卡：{0} / {1}", _settings.Slot1AdapterName, _settings.Slot2AdapterName),
                "✓",
                DarkTheme.Success,
                DarkTheme.BannerSuccessBg);

            Task t = RefreshLiveStateAsync(forceDeepCheck: true);
        }

        private static float DetectDpiScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    float scale = g.DpiX / 96f;
                    return scale < 1f ? 1f : scale;
                }
            }
            catch
            {
                return 1f;
            }
        }

        private int S(int logicalPx)
        {
            return DarkTheme.Scale(logicalPx, _dpiScale);
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!_allowFirstShow && _startHiddenInTray)
            {
                value = false;
                if (!IsHandleCreated) CreateHandle();
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.ApplyWindows11DarkWindowChrome(Handle, DarkTheme.WindowBg, DarkTheme.BorderSubtle);
            if (_isInitialized) EnsureBackgroundServicesStarted();
        }

        private void EnsureBackgroundServicesStarted()
        {
            if (_servicesStarted || !_isInitialized) return;
            _servicesStarted = true;

            _ipHelperMonitor.Start();
            _logger.Info(string.Format(
                "事件监听已启动（iphlpapi Route={0}(rc={1}), Interface={2}(rc={3})，低频兜底间隔=30s）。",
                _ipHelperMonitor.IsRouteNotificationActive,
                _ipHelperMonitor.LastRouteError,
                _ipHelperMonitor.IsInterfaceNotificationActive,
                _ipHelperMonitor.LastInterfaceError));

            _fallbackRefreshTimer.Start();
            _scheduleTimer.Start();
            _failoverGuard.Start();
            SyncGlobalHotkeyRegistration(notifyOnFailure: false);
            Task t = RefreshLiveStateAsync(forceDeepCheck: true);
        }

        protected override void WndProc(ref Message m)
        {
            if (_hotkeyManager != null && _hotkeyManager.HandleWindowMessage(ref m))
            {
                return;
            }

            if (m.Msg == NativeMethods.WM_SYSCOMMAND &&
                ((int)m.WParam & 0xFFF0) == NativeMethods.SC_MINIMIZE)
            {
                HideToTray();
                return;
            }

            base.WndProc(ref m);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized) HideToTray();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            base.OnFormClosing(e);
        }

        public void ShowFromTray()
        {
            ShowFromTrayOnPage(_currentPageIndex);
        }

        private void ShowFromTrayOnPage(int pageIndex)
        {
            _closeButton.ResetVisualState();
            _minimizeButton.ResetVisualState();
            _refreshButton.ResetVisualState();
            _allowFirstShow = true;
            ShowInTaskbar = true;

            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            NativeMethods.ApplyWindows11DarkWindowChrome(Handle, DarkTheme.WindowBg, DarkTheme.BorderSubtle);
            Activate();
            NativeMethods.SetForegroundWindow(Handle);

            SwitchToPage(pageIndex);
            Task t = RefreshLiveStateAsync(forceDeepCheck: false);
        }

        private void HideToTray()
        {
            SaveCurrentWindowPosition();
            HideToast();
            _trafficTimer.Stop();
            _hasTrafficSample = false;
            _appConnectionsPage.DeactivatePage();
            _settingsPage.DeactivatePage();
            _closeButton.ResetVisualState();
            _minimizeButton.ResetVisualState();
            _refreshButton.ResetVisualState();
            Hide();
            ShowInTaskbar = false;
        }

        private void ExitApplication()
        {
            _logger.Info("用户从托盘菜单退出程序。");
            _allowExit = true;
            CleanupResources();
            Application.Exit();
        }

        private void ScheduleDebouncedRefresh()
        {
            _networkChangeDebounceTimer.Stop();
            _networkChangeDebounceTimer.Start();
        }

        private async Task RefreshLiveStateAsync(bool forceDeepCheck)
        {
            if (Interlocked.CompareExchange(ref _refreshInFlight, 1, 0) != 0) return;
            try
            {
                NetworkSnapshot snap = await _coordinator.RefreshSnapshotAsync(forceDeepCheck: forceDeepCheck);
                PostToUi(() => ApplyUiState(snap, _coordinator.CurrentProgress, _coordinator.PauseState));
            }
            catch (Exception ex)
            {
                _logger.Warn("刷新实时状态异常：" + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _refreshInFlight, 0);
            }
        }

        private async Task TriggerMetricDefaultSwitchAsync(bool toSlot2, bool showBalloonWhenHidden = false, string prefixLabel = null)
        {
            _failoverGuard.ResetState();
            PostToUi(() =>
            {
                _stickyAlertActive = false;
                HideToast();
            });

            SwitchResult result = await _coordinator.SetDefaultRouteByMetricAsync(toSlot2);
            if (!result.IsSuccess) _logger.Warn("改跃点切默认网络失败：" + result.Message);

            PostToUi(() =>
            {
                if (result.Kind == SwitchOutcomeKind.Succeeded) MarkPublicIpStripStale();
                HandleSwitchResultFeedback(result);
                ApplyUiState(result.LatestSnapshot, _coordinator.CurrentProgress, result.PauseState);

                if (!Visible && (showBalloonWhenHidden || !result.IsSuccess))
                {
                    string balloonMsg = string.IsNullOrEmpty(prefixLabel) ? result.Message : (prefixLabel + result.Message);
                    _tray.ShowBalloon("双线网卡切换", balloonMsg, result.IsSuccess ? ToolTipIcon.Info : ToolTipIcon.Error);
                }
            });
        }

        private async Task TriggerSwitchAsync(SwitchAction action, bool isScheduled, string scheduledTimeLabel = null, bool showBalloonWhenHidden = false)
        {
            _failoverGuard.ResetState();
            PostToUi(() =>
            {
                _stickyAlertActive = false;
                HideToast();
            });

            string timeText = string.IsNullOrEmpty(scheduledTimeLabel) ? _scheduleService.TargetTimeText : scheduledTimeLabel;
            SwitchResult result = await _coordinator.ExecuteSwitchAsync(action, isScheduled, timeText);
            if (!result.IsSuccess) _logger.Warn("切换结果：" + result.Message);

            PostToUi(() =>
            {
                if (result.Kind == SwitchOutcomeKind.Succeeded) MarkPublicIpStripStale();
                HandleSwitchResultFeedback(result);
                ApplyUiState(result.LatestSnapshot, _coordinator.CurrentProgress, result.PauseState);

                if (!Visible && (isScheduled || showBalloonWhenHidden || !result.IsSuccess))
                {
                    ToolTipIcon tipIcon;
                    switch (result.Kind)
                    {
                        case SwitchOutcomeKind.Succeeded:
                        case SwitchOutcomeKind.NoOpAlreadyInTargetState:
                            tipIcon = ToolTipIcon.Info;
                            break;
                        case SwitchOutcomeKind.PausedUnconfirmedCommand:
                        case SwitchOutcomeKind.RolledBackAfterTargetFailure:
                            tipIcon = ToolTipIcon.Warning;
                            break;
                        default:
                            tipIcon = ToolTipIcon.Error;
                            break;
                    }
                    _tray.ShowBalloon("双线网卡切换", result.Message, tipIcon);
                }
            });
        }

        private async Task HandleResumePauseClickedAsync()
        {
            _resumePauseButton.Enabled = false;
            try
            {
                ResumeCheckResult res = await _coordinator.TryVerifyAndResumeAsync();
                if (res.Resumed)
                {
                    _stickyAlertActive = false;
                    ShowToast("已重新核对实时状态，切换功能恢复", "✓", DarkTheme.Success, DarkTheme.BannerSuccessBg);
                }
                else
                {
                    ShowToast("Windows 仍未结束上条指令，继续暂停", "!", DarkTheme.Warning, DarkTheme.BannerWarningBg);
                }
                ApplyUiState(res.Snapshot, _coordinator.CurrentProgress, _coordinator.PauseState);
            }
            finally
            {
                _resumePauseButton.Enabled = true;
            }
        }

        private async void OnScheduleTimerTick(object sender, EventArgs e)
        {
            await CheckAndExecuteScheduleRuleAsync(1);
            await CheckAndExecuteScheduleRuleAsync(2);
        }

        private void OnSystemNetworkChanged(object sender, EventArgs e)
        {
            PostToUi(ScheduleDebouncedRefresh);
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                _logger.Info("系统进入休眠/睡眠状态。");
                return;
            }
            if (e.Mode != PowerModes.Resume) return;

            PostToUi(() =>
            {
                bool missed1 = _scheduleService.NotifyPowerResumed();
                bool missed2 = _scheduleService2.NotifyPowerResumed();
                _failoverGuard.ResetState();
                RefreshScheduleTile();
                RefreshFailoverTile();
                _settingsPage.RefreshAllUi();

                if (missed1 || missed2)
                {
                    string skipped = missed1 && missed2
                        ? string.Format("{0} 与 {1}", _scheduleService.TargetTimeText, _scheduleService2.TargetTimeText)
                        : (missed1 ? _scheduleService.TargetTimeText : _scheduleService2.TargetTimeText);
                    _logger.Info(string.Format("系统从休眠恢复，期间错过了今日 {0} 定时切换，按规则当天跳过。", skipped));
                    ShowToast(string.Format("休眠错过今日 {0} 定时，当天跳过", skipped), "i", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
                }
                else
                {
                    _logger.Info("系统从休眠恢复，正在重新核对网卡实时状态。");
                }

                Task t = RefreshLiveStateAsync(forceDeepCheck: true);
            });
        }

        private void ApplyUiState(NetworkSnapshot snapshot, SwitchProgress progress, SwitchPauseState pauseState)
        {
            bool locked = progress.IsBusy || pauseState.IsPaused;
            UpdateUnifiedCardState(_slot1Card, snapshot, 1, locked);
            UpdateUnifiedCardState(_slot2Card, snapshot, 2, locked);

            if (progress.IsBusy)
            {
                _modePillLabel.SetAppearance("后台切换中", DarkTheme.DualAccent, Color.FromArgb(30, 48, 66), Color.FromArgb(95, DarkTheme.DualAccent));
            }
            else if (pauseState.IsPaused)
            {
                _modePillLabel.SetAppearance("已暂停保护", DarkTheme.Warning, DarkTheme.BannerWarningBg, DarkTheme.Warning);
            }
            else
            {
                Color s1Accent = TrayIconRenderer.ResolveAccentColor(_slot1Logo);
                Color s2Accent = TrayIconRenderer.ResolveAccentColor(_slot2Logo);
                switch (snapshot.Mode)
                {
                    case NetworkMode.TelecomOnly:
                        _modePillLabel.SetAppearance(snapshot.ModeDisplayName, s1Accent, Color.FromArgb(20, 38, 62), Color.FromArgb(100, s1Accent));
                        break;
                    case NetworkMode.MobileOnly:
                        _modePillLabel.SetAppearance(snapshot.ModeDisplayName, s2Accent, Color.FromArgb(18, 48, 42), Color.FromArgb(100, s2Accent));
                        break;
                    case NetworkMode.BothEnabled:
                        _modePillLabel.SetAppearance(snapshot.ModeDisplayName, DarkTheme.DualAccent, Color.FromArgb(24, 42, 60), Color.FromArgb(100, DarkTheme.DualAccent));
                        break;
                    default:
                        _modePillLabel.SetAppearance(snapshot.ModeDisplayName, DarkTheme.Warning, DarkTheme.BannerWarningBg, Color.FromArgb(120, DarkTheme.Warning));
                        break;
                }
            }

            _refreshButton.Enabled = !progress.IsBusy;
            UpdateAlertBarVisibility(progress, pauseState);

            int activeDefaultSlot = 0;
            if (snapshot.IsCurrentNetworkSlot(1)) activeDefaultSlot = 1;
            else if (snapshot.IsCurrentNetworkSlot(2)) activeDefaultSlot = 2;

            UpdateWindowIcon(snapshot.Mode, activeDefaultSlot);
            _tray.UpdateState(snapshot, progress, pauseState);
        }

        private void HandleSwitchResultFeedback(SwitchResult result)
        {
            switch (result.Kind)
            {
                case SwitchOutcomeKind.Succeeded:
                    _stickyAlertActive = false;
                    ShowToast(result.Message, "✓", DarkTheme.Success, DarkTheme.BannerSuccessBg);
                    break;
                case SwitchOutcomeKind.NoOpAlreadyInTargetState:
                    _stickyAlertActive = false;
                    ShowToast(result.Message, "i", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
                    break;
                case SwitchOutcomeKind.PausedUnconfirmedCommand:
                    _stickyAlertActive = false;
                    break;
                case SwitchOutcomeKind.RolledBackAfterTargetFailure:
                    SetStickyAlert("切换失败并已自动回滚原线路", result.Message, DarkTheme.BannerWarningBg, DarkTheme.Warning, DarkTheme.Warning);
                    break;
                default:
                    SetStickyAlert("网卡切换未完成", result.Message, DarkTheme.BannerErrorBg, DarkTheme.Danger, DarkTheme.Danger);
                    break;
            }
        }

        private void SetStickyAlert(string title, string detail, Color bg, Color border, Color titleColor)
        {
            _stickyAlertActive = true;
            _stickyAlertTitle = title;
            _stickyAlertDetail = detail;
            _stickyAlertBg = bg;
            _stickyAlertBorder = border;
            _stickyAlertTitleColor = titleColor;
        }

        private void UpdateAlertBarVisibility(SwitchProgress progress, SwitchPauseState pauseState)
        {
            int fullTextW = _alertBar.Width - S(26);
            bool shouldShow;

            if (progress.IsBusy)
            {
                shouldShow = true;
                _alertBar.FillColor = DarkTheme.BannerInfoBg;
                _alertBar.BorderColor = DarkTheme.DualAccent;
                _alertTitle.Text = progress.IsScheduled ? "正在执行定时切换..." : "正在后台切换网卡...";
                _alertTitle.ForeColor = DarkTheme.DualAccent;
                _alertTitle.Width = fullTextW;
                _alertDetail.Text = progress.StatusMessage;
                _alertDetail.Width = fullTextW;
                _resumePauseButton.Visible = false;
                _dismissAlertButton.Visible = false;
            }
            else if (pauseState.IsPaused)
            {
                shouldShow = true;
                int pausedW = _resumePauseButton.Left - S(22);
                _alertBar.FillColor = DarkTheme.BannerWarningBg;
                _alertBar.BorderColor = DarkTheme.Warning;
                _alertTitle.Text = pauseState.HasPendingOsCall
                    ? "切换已暂停：等待 Windows 结束上条指令"
                    : "切换已暂停：Windows 未确认启停完成";
                _alertTitle.ForeColor = DarkTheme.Warning;
                _alertTitle.Width = pausedW;
                _alertDetail.Text = pauseState.Reason ?? "为避免两条启停指令冲突，已暂停后续切换。";
                _alertDetail.Width = pausedW;
                _resumePauseButton.Visible = true;
                _dismissAlertButton.Visible = false;
            }
            else if (_stickyAlertActive)
            {
                shouldShow = true;
                int alertW = _dismissAlertButton.Left - S(20);
                _alertBar.FillColor = _stickyAlertBg;
                _alertBar.BorderColor = _stickyAlertBorder;
                _alertTitle.Text = _stickyAlertTitle;
                _alertTitle.ForeColor = _stickyAlertTitleColor;
                _alertTitle.Width = alertW;
                _alertDetail.Text = _stickyAlertDetail;
                _alertDetail.Width = alertW;
                _resumePauseButton.Visible = false;
                _dismissAlertButton.Visible = true;
            }
            else
            {
                shouldShow = false;
            }

            bool changed = _alertBar.Visible != shouldShow;
            _alertBar.Visible = shouldShow;
            if (shouldShow) _alertBar.Invalidate();
            if (changed) ReflowLayout();
        }

        private void UpdateWindowIcon(NetworkMode mode, int activeDefaultSlot = 0)
        {
            if (_lastWindowIconMode.HasValue &&
                _lastWindowIconMode.Value == mode &&
                _lastWindowIconDefaultSlot == activeDefaultSlot)
            {
                return;
            }

            _lastWindowIconMode = mode;
            _lastWindowIconDefaultSlot = activeDefaultSlot;

            ManagedIconHandle next = TrayIconRenderer.CreateTrayIcon(mode, false, 0, false, 64, _slot1Logo, _slot2Logo, activeDefaultSlot);
            ManagedIconHandle old = _windowIconHandle;
            _windowIconHandle = next;
            Icon = next.Icon;
            if (old != null) old.Dispose();
        }

        private void PostToUi(Action action)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                if (InvokeRequired) BeginInvoke(action);
                else action();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void CleanupResources()
        {
            if (_cleanedUp) return;
            _cleanedUp = true;

            NetworkChange.NetworkAvailabilityChanged -= OnSystemNetworkChanged;
            NetworkChange.NetworkAddressChanged -= OnSystemNetworkChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;

            _ipHelperMonitor.Dispose();
            _failoverGuard.Dispose();
            _hotkeyManager.Dispose();

            _fallbackRefreshTimer.Stop();
            _fallbackRefreshTimer.Dispose();
            _scheduleTimer.Stop();
            _scheduleTimer.Dispose();
            _networkChangeDebounceTimer.Stop();
            _networkChangeDebounceTimer.Dispose();
            _trafficTimer.Stop();
            _trafficTimer.Dispose();

            _tray.Dispose();
            _toolTip.Dispose();

            if (_windowIconHandle != null)
            {
                _windowIconHandle.Dispose();
                _windowIconHandle = null;
            }
            if (_headerIconBox.Image != null)
            {
                _headerIconBox.Image.Dispose();
                _headerIconBox.Image = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) CleanupResources();
            base.Dispose(disposing);
        }
    }
}
