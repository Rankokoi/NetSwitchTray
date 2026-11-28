using System;
using System.Drawing;
using System.Windows.Forms;
using NetSwitchTray.Models;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace NetSwitchTray.UI
{
    /// <summary>
    /// 管理系统托盘图标、高 DPI 精准居中对齐的深色右键菜单、悬停状态提示与后台切换进度动画。
    /// 支持自定义网卡名称、双启用下改跃点切默认出口、配置网卡与查看日志入口。
    /// </summary>
    internal sealed class TrayController : IDisposable
    {
        private readonly float _dpiScale;
        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _statusHeaderItem;
        private readonly ToolStripMenuItem _switchSlot2Item;
        private readonly ToolStripMenuItem _switchSlot1Item;
        private readonly ToolStripMenuItem _enableBothItem;
        private readonly ToolStripSeparator _metricSep;
        private readonly ToolStripMenuItem _metricDefaultSlot1Item;
        private readonly ToolStripMenuItem _metricDefaultSlot2Item;
        private readonly ToolStripMenuItem _openWindowItem;
        private readonly ToolStripMenuItem _openAppConnectionsItem;
        private readonly ToolStripMenuItem _openAdapterSettingsItem;
        private readonly ToolStripMenuItem _openLogItem;
        private readonly ToolStripMenuItem _exitItem;
        private readonly ToolStripSeparator _sep1;
        private readonly ToolStripSeparator _sep2;

        private Bitmap _slot2MenuIcon;
        private Bitmap _slot1MenuIcon;
        private readonly Bitmap _dualMenuIcon;

        private readonly WinFormsTimer _animationTimer;
        private ManagedIconHandle _currentIconHandle;

        private string _slot1Name;
        private string _slot2Name;
        private OperatorLogoKind _slot1Logo;
        private OperatorLogoKind _slot2Logo;
        private NetworkSnapshot _snapshot = NetworkSnapshot.Empty;
        private SwitchProgress _progress = SwitchProgress.Idle;
        private SwitchPauseState _pauseState = SwitchPauseState.None;
        private int _animationFrame;
        private bool _disposed;

        private bool _hasRenderedIcon;
        private NetworkMode _lastRenderedMode;
        private int _lastRenderedDefaultSlot;
        private bool _lastRenderedBusy;
        private bool _lastRenderedPaused;
        private int _lastRenderedFrame;
        private int _lastRenderedPixelSize;

        public event Action<SwitchAction> SwitchRequested;
        public event Action<bool> MetricDefaultRequested;
        public event Action QuickToggleRequested;
        public event Action OpenMainWindowRequested;
        public event Action OpenAppConnectionsRequested;
        public event Action OpenAdapterSettingsRequested;
        public event Action OpenLogViewerRequested;
        public event Action ExitRequested;
        public event Action MenuOpeningRequested;

        public TrayController(float dpiScale = 1f, string slot1Name = NetworkSnapshot.TelecomName, string slot2Name = NetworkSnapshot.MobileName)
        {
            _dpiScale = dpiScale < 1f ? 1f : dpiScale;
            _slot1Name = string.IsNullOrWhiteSpace(slot1Name) ? NetworkSnapshot.TelecomName : slot1Name.Trim();
            _slot2Name = string.IsNullOrWhiteSpace(slot2Name) ? NetworkSnapshot.MobileName : slot2Name.Trim();
            _slot1Logo = TrayIconRenderer.ResolveOperatorLogo(_slot1Name, OperatorLogoKind.Telecom);
            _slot2Logo = TrayIconRenderer.ResolveOperatorLogo(_slot2Name, OperatorLogoKind.Mobile);

            _slot2MenuIcon = TrayIconRenderer.RenderLogoBitmap(_slot2Logo, 48);
            _slot1MenuIcon = TrayIconRenderer.RenderLogoBitmap(_slot1Logo, 48);
            _dualMenuIcon = TrayIconRenderer.RenderLogoBitmap(OperatorLogoKind.Dual, 48);

            _menu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(),
                ShowImageMargin = true,
                ShowCheckMargin = false,
                AutoSize = true,
                Padding = new Padding(0, S(6), 0, S(6)),
                Font = DarkTheme.CreateFont(9.2f),
                BackColor = Color.FromArgb(34, 37, 44),
                ForeColor = DarkTheme.TextPrimary
            };

            _statusHeaderItem = CreateMenuItem("当前：检测中...", null, isHeader: true);
            _statusHeaderItem.Enabled = false;
            _statusHeaderItem.Tag = "header";

            _switchSlot2Item = CreateMenuItem("切到" + _slot2Name, _slot2MenuIcon, isHeader: false);
            _switchSlot2Item.Click += (s, e) => { Action<SwitchAction> h = SwitchRequested; if (h != null) h(SwitchAction.ToMobile); };

            _switchSlot1Item = CreateMenuItem("切到" + _slot1Name, _slot1MenuIcon, isHeader: false);
            _switchSlot1Item.Click += (s, e) => { Action<SwitchAction> h = SwitchRequested; if (h != null) h(SwitchAction.ToTelecom); };

            _enableBothItem = CreateMenuItem("同时启用", _dualMenuIcon, isHeader: false);
            _enableBothItem.Click += (s, e) => { Action<SwitchAction> h = SwitchRequested; if (h != null) h(SwitchAction.EnableBoth); };

            _metricSep = CreateSeparator();
            _metricSep.Visible = false;

            _metricDefaultSlot1Item = CreateMenuItem("默认走" + _slot1Name + "（改跃点）", _slot1MenuIcon, isHeader: false);
            _metricDefaultSlot1Item.Visible = false;
            _metricDefaultSlot1Item.Click += (s, e) => { Action<bool> h = MetricDefaultRequested; if (h != null) h(false); };

            _metricDefaultSlot2Item = CreateMenuItem("默认走" + _slot2Name + "（改跃点）", _slot2MenuIcon, isHeader: false);
            _metricDefaultSlot2Item.Visible = false;
            _metricDefaultSlot2Item.Click += (s, e) => { Action<bool> h = MetricDefaultRequested; if (h != null) h(true); };

            _openWindowItem = CreateMenuItem("打开主窗口", null, isHeader: false);
            _openWindowItem.Click += (s, e) => { Action h = OpenMainWindowRequested; if (h != null) h(); };

            _openAppConnectionsItem = CreateMenuItem("应用走线", null, isHeader: false);
            _openAppConnectionsItem.Click += (s, e) => { Action h = OpenAppConnectionsRequested; if (h != null) h(); };

            _openAdapterSettingsItem = CreateMenuItem("网络与定时设置", null, isHeader: false);
            _openAdapterSettingsItem.Click += (s, e) => { Action h = OpenAdapterSettingsRequested; if (h != null) h(); };

            _openLogItem = CreateMenuItem("查看日志", null, isHeader: false);
            _openLogItem.Click += (s, e) => { Action h = OpenLogViewerRequested; if (h != null) h(); };

            _exitItem = CreateMenuItem("退出程序", null, isHeader: false);
            _exitItem.Click += (s, e) => { Action h = ExitRequested; if (h != null) h(); };

            _sep1 = CreateSeparator();
            _sep2 = CreateSeparator();

            _menu.Items.AddRange(new ToolStripItem[]
            {
                _statusHeaderItem,
                _sep1,
                _switchSlot2Item,
                _switchSlot1Item,
                _enableBothItem,
                _metricSep,
                _metricDefaultSlot1Item,
                _metricDefaultSlot2Item,
                _sep2,
                _openWindowItem,
                _openAppConnectionsItem,
                _openAdapterSettingsItem,
                _openLogItem,
                _exitItem
            });

            ResizeMenuItems();

            _menu.Opening += (s, e) =>
            {
                ResizeMenuItems();
                Action h = MenuOpeningRequested;
                if (h != null) h();
            };

            _notifyIcon = new NotifyIcon
            {
                ContextMenuStrip = _menu,
                Visible = true,
                Text = "双线网卡切换 - 检测中..."
            };

            _notifyIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    Action h = OpenMainWindowRequested;
                    if (h != null) h();
                }
                else if (e.Button == MouseButtons.Middle)
                {
                    Action h = QuickToggleRequested;
                    if (h != null) h();
                }
            };
            _notifyIcon.DoubleClick += (s, e) =>
            {
                Action h = OpenMainWindowRequested;
                if (h != null) h();
            };

            _animationTimer = new WinFormsTimer
            {
                Interval = 130
            };
            _animationTimer.Tick += (s, e) =>
            {
                _animationFrame = (_animationFrame + 1) % 12;
                RenderCurrentIcon();
            };

            RenderCurrentIcon();
        }

        public void UpdateAdapterNames(string slot1Name, string slot2Name)
        {
            _slot1Name = string.IsNullOrWhiteSpace(slot1Name) ? NetworkSnapshot.TelecomName : slot1Name.Trim();
            _slot2Name = string.IsNullOrWhiteSpace(slot2Name) ? NetworkSnapshot.MobileName : slot2Name.Trim();
            _slot1Logo = TrayIconRenderer.ResolveOperatorLogo(_slot1Name, OperatorLogoKind.Telecom);
            _slot2Logo = TrayIconRenderer.ResolveOperatorLogo(_slot2Name, OperatorLogoKind.Mobile);

            Bitmap old1 = _slot1MenuIcon;
            Bitmap old2 = _slot2MenuIcon;
            _slot1MenuIcon = TrayIconRenderer.RenderLogoBitmap(_slot1Logo, 48);
            _slot2MenuIcon = TrayIconRenderer.RenderLogoBitmap(_slot2Logo, 48);

            _switchSlot2Item.Text = "切到" + _slot2Name;
            _switchSlot2Item.Image = _slot2MenuIcon;
            _switchSlot1Item.Text = "切到" + _slot1Name;
            _switchSlot1Item.Image = _slot1MenuIcon;
            _metricDefaultSlot1Item.Text = "默认走" + _slot1Name + "（改跃点）";
            _metricDefaultSlot1Item.Image = _slot1MenuIcon;
            _metricDefaultSlot2Item.Text = "默认走" + _slot2Name + "（改跃点）";
            _metricDefaultSlot2Item.Image = _slot2MenuIcon;

            if (old1 != null) old1.Dispose();
            if (old2 != null) old2.Dispose();

            _hasRenderedIcon = false;
            RenderCurrentIcon();
            ResizeMenuItems();
        }

        private ToolStripMenuItem CreateMenuItem(string text, Image image, bool isHeader)
        {
            var item = new ToolStripMenuItem(text, image)
            {
                AutoSize = false,
                Size = new Size(S(216), isHeader ? S(30) : S(34)),
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            if (isHeader)
            {
                item.Font = DarkTheme.CreateFont(8.5f, FontStyle.Bold);
            }
            return item;
        }

        private ToolStripSeparator CreateSeparator()
        {
            return new ToolStripSeparator
            {
                AutoSize = false,
                Size = new Size(S(216), S(10)),
                Margin = Padding.Empty
            };
        }

        private void ResizeMenuItems()
        {
            int targetW = S(216);
            foreach (ToolStripItem item in _menu.Items)
            {
                if (!item.Available) continue;
                ToolStripMenuItem mi = item as ToolStripMenuItem;
                if (mi == null) continue;

                bool isHeader = mi.Tag is string && string.Equals((string)mi.Tag, "header", StringComparison.Ordinal);
                Font f = mi.Font ?? _menu.Font;
                Size measured = TextRenderer.MeasureText(mi.Text ?? string.Empty, f, Size.Empty, TextFormatFlags.NoPadding);
                int needed = (isHeader ? S(28) : S(58)) + measured.Width;
                if (needed > targetW)
                {
                    targetW = Math.Min(needed, S(340));
                }
            }

            _menu.SuspendLayout();
            foreach (ToolStripItem item in _menu.Items)
            {
                item.Width = targetW;
            }
            _menu.ResumeLayout(true);
        }

        private int S(int logicalPx)
        {
            return DarkTheme.Scale(logicalPx, _dpiScale);
        }

        public void UpdateState(NetworkSnapshot snapshot, SwitchProgress progress, SwitchPauseState pauseState)
        {
            if (_disposed) return;

            _snapshot = snapshot;
            _progress = progress;
            _pauseState = pauseState;

            UpdateMenuItems();
            UpdateTooltip();

            if (_progress.IsBusy)
            {
                if (!_animationTimer.Enabled)
                {
                    _animationFrame = 0;
                    _animationTimer.Start();
                }
            }
            else
            {
                if (_animationTimer.Enabled)
                {
                    _animationTimer.Stop();
                }
            }

            RenderCurrentIcon();
        }

        public void ShowBalloon(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
        {
            if (_disposed || !_notifyIcon.Visible) return;
            try
            {
                _notifyIcon.ShowBalloonTip(3500, title, message, icon);
            }
            catch
            {
            }
        }

        private void UpdateMenuItems()
        {
            if (_progress.IsBusy)
            {
                _statusHeaderItem.Text = "切换中：" + _progress.StatusMessage;
            }
            else if (_pauseState.IsPaused)
            {
                _statusHeaderItem.Text = "状态：已暂停切换（等待确认）";
            }
            else
            {
                _statusHeaderItem.Text = "当前：" + _snapshot.ModeDisplayName;
            }

            ButtonStates buttons = ButtonStates.Compute(_snapshot, _progress.IsBusy, _pauseState.IsPaused);
            _switchSlot2Item.Enabled = buttons.CanSwitchToMobile;
            _switchSlot1Item.Enabled = buttons.CanSwitchToTelecom;
            _enableBothItem.Enabled = buttons.CanEnableBoth;

            bool showMetricActions = _snapshot.Mode == NetworkMode.BothEnabled;
            _metricSep.Visible = showMetricActions;
            _metricDefaultSlot1Item.Visible = showMetricActions;
            _metricDefaultSlot2Item.Visible = showMetricActions;

            if (showMetricActions)
            {
                bool activeAllowed = !_progress.IsBusy && !_pauseState.IsPaused;
                bool slot1IsPrimary = string.Equals(_snapshot.ActiveDefaultAdapterName, _snapshot.Telecom.Name, StringComparison.OrdinalIgnoreCase);
                bool slot2IsPrimary = string.Equals(_snapshot.ActiveDefaultAdapterName, _snapshot.Mobile.Name, StringComparison.OrdinalIgnoreCase);

                _metricDefaultSlot1Item.Enabled = activeAllowed && _snapshot.Telecom.IsLinkReady && !slot1IsPrimary;
                _metricDefaultSlot2Item.Enabled = activeAllowed && _snapshot.Mobile.IsLinkReady && !slot2IsPrimary;
            }

            ResizeMenuItems();
        }

        private void UpdateTooltip()
        {
            string text;
            if (_progress.IsBusy)
            {
                text = "双线网卡切换 - 切换中\n" + _progress.StatusMessage;
            }
            else if (_pauseState.IsPaused)
            {
                text = "双线网卡切换 - 已暂停切换\nWindows 未确认上条指令结束";
            }
            else
            {
                string s1 = FormatAdapterBrief(_snapshot.Telecom);
                string s2 = FormatAdapterBrief(_snapshot.Mobile);

                text = string.Format("双线网卡切换 · {0}\n{1}:{2} | {3}:{4}",
                    _snapshot.ModeDisplayName,
                    _snapshot.Telecom.Name, s1,
                    _snapshot.Mobile.Name, s2);
            }

            _notifyIcon.Text = text.Length <= 63 ? text : text.Substring(0, 62) + "…";
        }

        private static string FormatAdapterBrief(AdapterState state)
        {
            if (!state.Exists) return "未找到";
            if (!state.IsEnabled) return "停用";
            if (!state.IsLinkReady) return "未就绪";
            if (state.DefaultRouteMetric.HasValue)
            {
                return state.IsPrimaryDefaultRoute
                    ? string.Format("默认({0})", state.DefaultRouteMetric.Value)
                    : string.Format("跃点{0}", state.DefaultRouteMetric.Value);
            }
            return "已连接";
        }

        private int ResolveActiveDefaultSlot()
        {
            string active = _snapshot.ActiveDefaultAdapterName;
            if (string.Equals(active, _snapshot.Telecom.Name, StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(active, _snapshot.Mobile.Name, StringComparison.OrdinalIgnoreCase)) return 2;
            return 0;
        }

        private void RenderCurrentIcon()
        {
            if (_disposed) return;

            int effectiveFrame = _progress.IsBusy ? _animationFrame : 0;
            int activeDefaultSlot = ResolveActiveDefaultSlot();
            int trayPixelSize = NativeMethods.GetTrayIconPixelSize();
            if (_hasRenderedIcon &&
                _lastRenderedMode == _snapshot.Mode &&
                _lastRenderedDefaultSlot == activeDefaultSlot &&
                _lastRenderedBusy == _progress.IsBusy &&
                _lastRenderedPaused == _pauseState.IsPaused &&
                _lastRenderedFrame == effectiveFrame &&
                _lastRenderedPixelSize == trayPixelSize)
            {
                return;
            }

            ManagedIconHandle nextHandle = TrayIconRenderer.CreateTrayIcon(
                _snapshot.Mode,
                _progress.IsBusy,
                effectiveFrame,
                _pauseState.IsPaused,
                trayPixelSize,
                _slot1Logo,
                _slot2Logo,
                activeDefaultSlot);

            ManagedIconHandle oldHandle = _currentIconHandle;
            _currentIconHandle = nextHandle;
            _notifyIcon.Icon = nextHandle.Icon;
            if (oldHandle != null) oldHandle.Dispose();

            _hasRenderedIcon = true;
            _lastRenderedMode = _snapshot.Mode;
            _lastRenderedDefaultSlot = activeDefaultSlot;
            _lastRenderedBusy = _progress.IsBusy;
            _lastRenderedPaused = _pauseState.IsPaused;
            _lastRenderedFrame = effectiveFrame;
            _lastRenderedPixelSize = trayPixelSize;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _animationTimer.Stop();
            _animationTimer.Dispose();

            _notifyIcon.Visible = false;
            _notifyIcon.Icon = null;
            _notifyIcon.Dispose();

            if (_currentIconHandle != null)
            {
                _currentIconHandle.Dispose();
                _currentIconHandle = null;
            }

            _menu.Dispose();
            _slot2MenuIcon.Dispose();
            _slot1MenuIcon.Dispose();
            _dualMenuIcon.Dispose();
        }
    }
}
