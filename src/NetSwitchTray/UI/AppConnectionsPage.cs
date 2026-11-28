using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;
using NetSwitchTray.Models;
using NetSwitchTray.Services;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace NetSwitchTray.UI
{
    /// <summary>
    /// 嵌入主窗口的「应用走线」页面：仅在切到此页且窗口可见时每 2 秒轻扫桌面应用，离开此页立即停扫（0 占用）。
    /// </summary>
    internal sealed class AppConnectionsPage : Panel
    {
        private readonly AppSettings _settings;
        private readonly Func<NetworkSnapshot> _snapshotProvider;
        private readonly RollingFileLogger _logger;
        private readonly float _dpiScale;

        private Color _slot1Accent;
        private Color _slot2Accent;

        private readonly DarkSmallButton _filterToggleBtn;
        private readonly DarkSmallButton _clearAllStickyBtn;
        private readonly DarkSmallButton _refreshBtn;
        private readonly AppListPanel _listPanel;
        private readonly WinFormsTimer _autoRefreshTimer;

        private IList<OpenedAppNetworkInfo> _allApps = new List<OpenedAppNetworkInfo>();
        private int _activeDefaultSlot;
        private bool _scanInFlight;
        private bool _isActivePage;

        public event Action<string, string, Color, Color> ToastRequested;

        public AppConnectionsPage(
            AppSettings settings,
            Func<NetworkSnapshot> snapshotProvider,
            RollingFileLogger logger,
            float dpiScale,
            Size pageSize)
        {
            _settings = settings;
            _snapshotProvider = snapshotProvider;
            _logger = logger;
            _dpiScale = dpiScale;

            Size = pageSize;
            BackColor = DarkTheme.WindowBg;
            DoubleBuffered = true;

            ResolveAccents();

            int topH = S(26);
            _refreshBtn = new DarkSmallButton(
                "刷新",
                DarkTheme.CardBg,
                DarkTheme.ControlHoverBg,
                DarkTheme.TextSecondary,
                DarkTheme.BorderSubtle)
            {
                Location = new Point(Width - S(50), 0),
                Size = new Size(S(50), topH),
                HoverFgColor = Color.White
            };
            _refreshBtn.Click += async (s, e) => await RefreshAppsAsync();

            _clearAllStickyBtn = new DarkSmallButton(
                "清理全部旧线",
                Color.FromArgb(46, 36, 22),
                Color.FromArgb(66, 50, 28),
                DarkTheme.Warning,
                Color.FromArgb(120, DarkTheme.Warning))
            {
                Location = new Point(_refreshBtn.Left - S(6) - S(94), 0),
                Size = new Size(S(94), topH),
                Enabled = false
            };
            _clearAllStickyBtn.Click += OnClearAllStickyClicked;

            _filterToggleBtn = new DarkSmallButton(
                string.Empty,
                DarkTheme.CardBg,
                DarkTheme.ControlHoverBg,
                DarkTheme.TextSecondary,
                DarkTheme.BorderSubtle)
            {
                Location = new Point(0, 0),
                Size = new Size(S(152), topH)
            };
            _filterToggleBtn.Click += (s, e) =>
            {
                _settings.HideIdleApps = !_settings.HideIdleApps;
                SettingsStore.Save(_settings);
                RefreshFilterButtonStyle();
                ApplyFilterToList();
            };
            RefreshFilterButtonStyle();

            int listTop = topH + S(8);
            _listPanel = new AppListPanel(_settings, _slot1Accent, _slot2Accent, _dpiScale)
            {
                Location = new Point(0, listTop),
                Size = new Size(Width, Height - listTop)
            };
            _listPanel.ClearStickyClicked += OnClearSingleAppSticky;

            Controls.AddRange(new Control[] { _filterToggleBtn, _clearAllStickyBtn, _refreshBtn, _listPanel });

            _autoRefreshTimer = new WinFormsTimer { Interval = 2000 };
            _autoRefreshTimer.Tick += async (s, e) => await RefreshAppsAsync();
        }

        private int S(int px) { return DarkTheme.Scale(px, _dpiScale); }

        private void ResolveAccents()
        {
            OperatorLogoKind l1 = TrayIconRenderer.ResolveOperatorLogo(_settings.Slot1AdapterName, OperatorLogoKind.Telecom);
            OperatorLogoKind l2 = TrayIconRenderer.ResolveOperatorLogo(_settings.Slot2AdapterName, OperatorLogoKind.Mobile);
            _slot1Accent = TrayIconRenderer.ResolveAccentColor(l1);
            _slot2Accent = TrayIconRenderer.ResolveAccentColor(l2);
        }

        public void RefreshAdapterBranding()
        {
            ResolveAccents();
            _listPanel.UpdateAccents(_slot1Accent, _slot2Accent);
            _listPanel.Invalidate();
        }

        public void ActivatePage()
        {
            _isActivePage = true;
            _autoRefreshTimer.Start();
            Task t = RefreshAppsAsync();
        }

        public void DeactivatePage()
        {
            _isActivePage = false;
            _autoRefreshTimer.Stop();
        }

        private void RefreshFilterButtonStyle()
        {
            bool hideIdle = _settings.HideIdleApps;
            _filterToggleBtn.SetStyleColors(
                hideIdle ? "● 仅显示联网应用" : "○ 显示全部打开应用",
                hideIdle ? Color.FromArgb(24, 42, 62) : DarkTheme.CardBg,
                DarkTheme.ControlHoverBg,
                hideIdle ? DarkTheme.DualAccent : DarkTheme.TextSecondary,
                hideIdle ? Color.FromArgb(110, DarkTheme.DualAccent) : DarkTheme.BorderSubtle);
        }

        private async Task RefreshAppsAsync()
        {
            if (_scanInFlight || IsDisposed || !_isActivePage) return;
            _scanInFlight = true;
            try
            {
                NetworkSnapshot snap = _snapshotProvider();
                int activeSlot = snap.IsCurrentNetworkSlot(1) ? 1 : (snap.IsCurrentNetworkSlot(2) ? 2 : 0);
                string s1 = _settings.Slot1AdapterName;
                string s2 = _settings.Slot2AdapterName;

                IList<OpenedAppNetworkInfo> apps = await Task.Run(() => AppNetworkInspectorService.InspectOpenedApps(s1, s2));
                if (IsDisposed) return;

                _activeDefaultSlot = activeSlot;
                _allApps = apps;
                ApplyFilterToList();
            }
            catch
            {
                // 静默忽略单次扫描异常
            }
            finally
            {
                _scanInFlight = false;
            }
        }

        private void ApplyFilterToList()
        {
            var filtered = new List<OpenedAppNetworkInfo>();
            int totalSticky = 0;
            foreach (OpenedAppNetworkInfo app in _allApps)
            {
                if (_settings.HideIdleApps && app.Category == AppRouteCategory.Idle) continue;
                filtered.Add(app);
                totalSticky += GetStickyConnectionsForApp(app).Count;
            }

            _clearAllStickyBtn.Enabled = _activeDefaultSlot != 0 && totalSticky > 0;
            _listPanel.UpdateItems(filtered, _activeDefaultSlot);
        }

        private IList<TcpConnectionRecord> GetStickyConnectionsForApp(OpenedAppNetworkInfo app)
        {
            if (_activeDefaultSlot == 1) return app.Slot2Ipv4Tcp;
            if (_activeDefaultSlot == 2) return app.Slot1Ipv4Tcp;
            return new List<TcpConnectionRecord>();
        }

        private async void OnClearSingleAppSticky(OpenedAppNetworkInfo app)
        {
            IList<TcpConnectionRecord> sticky = GetStickyConnectionsForApp(app);
            if (sticky.Count == 0) return;

            int closed = await Task.Run(() => AppNetworkInspectorService.CloseStickyTcpConnections(sticky));
            string oldLine = _activeDefaultSlot == 1 ? _settings.Slot2AdapterName : _settings.Slot1AdapterName;
            _logger.Info(string.Format("已清理「{0}」在旧线路「{1}」上的 {2} 条粘滞 TCP 连接。", app.DisplayName, oldLine, closed));
            RaiseToast(string.Format("已清理「{0}」的 {1} 条旧线连接", app.DisplayName, closed), "✓", DarkTheme.Success, DarkTheme.BannerSuccessBg);
            await RefreshAppsAsync();
        }

        private async void OnClearAllStickyClicked(object sender, EventArgs e)
        {
            var allSticky = new List<TcpConnectionRecord>();
            foreach (OpenedAppNetworkInfo app in _allApps)
            {
                allSticky.AddRange(GetStickyConnectionsForApp(app));
            }
            if (allSticky.Count == 0) return;

            int closed = await Task.Run(() => AppNetworkInspectorService.CloseStickyTcpConnections(allSticky));
            _logger.Info(string.Format("已一键清理全部打开应用在非默认线路上的 {0} 条粘滞 TCP 连接。", closed));
            RaiseToast(string.Format("已清理全部 {0} 条旧线粘滞连接", closed), "✓", DarkTheme.Success, DarkTheme.BannerSuccessBg);
            await RefreshAppsAsync();
        }

        private void RaiseToast(string msg, string glyph, Color accent, Color fill)
        {
            Action<string, string, Color, Color> h = ToastRequested;
            if (h != null) h(msg, glyph, accent, fill);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _autoRefreshTimer != null)
            {
                _autoRefreshTimer.Stop();
                _autoRefreshTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class AppListPanel : Panel
        {
            private readonly AppSettings _settings;
            private Color _slot1Accent;
            private Color _slot2Accent;
            private readonly float _dpiScale;
            private readonly Dictionary<string, Bitmap> _iconCache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

            private IList<OpenedAppNetworkInfo> _items = new List<OpenedAppNetworkInfo>();
            private int _activeDefaultSlot;
            private int _scrollOffset;
            private int _hoveredClearIndex = -1;
            private readonly Dictionary<int, Rectangle> _clearBtnRects = new Dictionary<int, Rectangle>();

            public event Action<OpenedAppNetworkInfo> ClearStickyClicked;

            public AppListPanel(AppSettings settings, Color slot1Accent, Color slot2Accent, float dpiScale)
            {
                _settings = settings;
                _slot1Accent = slot1Accent;
                _slot2Accent = slot2Accent;
                _dpiScale = dpiScale;

                SetStyle(
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw,
                    true);
                BackColor = DarkTheme.CardBg;
            }

            private int RowHeight { get { return DarkTheme.Scale(48, _dpiScale); } }
            private int S(int px) { return DarkTheme.Scale(px, _dpiScale); }

            public void UpdateAccents(Color s1, Color s2)
            {
                _slot1Accent = s1;
                _slot2Accent = s2;
            }

            public void UpdateItems(IList<OpenedAppNetworkInfo> items, int activeDefaultSlot)
            {
                _items = items ?? new List<OpenedAppNetworkInfo>();
                _activeDefaultSlot = activeDefaultSlot;
                ClampScroll();
                Invalidate();
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                _scrollOffset += e.Delta > 0 ? -RowHeight : RowHeight;
                ClampScroll();
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int nextHover = -1;
                foreach (KeyValuePair<int, Rectangle> kv in _clearBtnRects)
                {
                    if (kv.Value.Contains(e.Location))
                    {
                        nextHover = kv.Key;
                        break;
                    }
                }
                if (nextHover != _hoveredClearIndex)
                {
                    _hoveredClearIndex = nextHover;
                    Cursor = nextHover >= 0 ? Cursors.Hand : Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (_hoveredClearIndex != -1)
                {
                    _hoveredClearIndex = -1;
                    Cursor = Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (e.Button != MouseButtons.Left) return;
                Focus();

                foreach (KeyValuePair<int, Rectangle> kv in _clearBtnRects)
                {
                    if (kv.Value.Contains(e.Location) && kv.Key >= 0 && kv.Key < _items.Count)
                    {
                        Action<OpenedAppNetworkInfo> h = ClearStickyClicked;
                        if (h != null) h(_items[kv.Key]);
                        return;
                    }
                }
            }

            private void ClampScroll()
            {
                int totalH = _items.Count * RowHeight + S(6);
                int maxScroll = Math.Max(0, totalH - Height);
                if (_scrollOffset < 0) _scrollOffset = 0;
                if (_scrollOffset > maxScroll) _scrollOffset = maxScroll;
            }

            private Bitmap GetAppIcon(string exePath)
            {
                if (string.IsNullOrWhiteSpace(exePath)) return null;
                Bitmap cached;
                if (_iconCache.TryGetValue(exePath, out cached)) return cached;

                Bitmap bmp = null;
                try
                {
                    using (Icon ico = Icon.ExtractAssociatedIcon(exePath))
                    {
                        if (ico != null) bmp = ico.ToBitmap();
                    }
                }
                catch { }

                _iconCache[exePath] = bmp;
                return bmp;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                _clearBtnRects.Clear();

                var outerRect = new Rectangle(0, 0, Width - 1, Height - 1);
                using (GraphicsPath outerPath = DarkTheme.CreateRoundedRectPath(outerRect, S(10)))
                using (var bgBrush = new SolidBrush(DarkTheme.CardBg))
                using (var borderPen = new Pen(DarkTheme.BorderSubtle, 1f))
                {
                    g.FillPath(bgBrush, outerPath);
                    g.DrawPath(borderPen, outerPath);
                }

                if (_items.Count == 0)
                {
                    using (Font f = DarkTheme.CreateFont(8.6f))
                    {
                        TextRenderer.DrawText(
                            g,
                            "当前没有符合条件的桌面打开程序",
                            f,
                            outerRect,
                            DarkTheme.TextMuted,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                    return;
                }

                g.SetClip(new Rectangle(1, 1, Width - 2, Height - 2));

                int rowH = RowHeight;
                int startY = S(3) - _scrollOffset;

                for (int i = 0; i < _items.Count; i++)
                {
                    int y = startY + i * rowH;
                    if (y + rowH < 0) continue;
                    if (y > Height) break;

                    DrawRow(g, i, _items[i], y, rowH);

                    if (i < _items.Count - 1)
                    {
                        using (var divPen = new Pen(DarkTheme.Divider, 1f))
                        {
                            g.DrawLine(divPen, S(12), y + rowH - 1, Width - S(12), y + rowH - 1);
                        }
                    }
                }

                int totalH = _items.Count * rowH + S(6);
                if (totalH > Height)
                {
                    int trackH = Height - S(10);
                    int thumbH = Math.Max(S(24), (int)((double)Height / totalH * trackH));
                    int thumbY = S(5) + (int)((double)_scrollOffset / (totalH - Height) * (trackH - thumbH));
                    using (var sbBrush = new SolidBrush(Color.FromArgb(90, 148, 163, 184)))
                    using (GraphicsPath sbPath = DarkTheme.CreateRoundedRectPath(new Rectangle(Width - S(6), thumbY, S(3), thumbH), S(2)))
                    {
                        g.FillPath(sbBrush, sbPath);
                    }
                }
            }

            private void DrawRow(Graphics g, int index, OpenedAppNetworkInfo app, int y, int rowH)
            {
                int padX = S(11);
                int iconSz = S(22);
                int iconY = y + (rowH - iconSz) / 2;

                Bitmap ico = GetAppIcon(app.ExePath);
                if (ico != null)
                {
                    g.DrawImage(ico, new Rectangle(padX, iconY, iconSz, iconSz));
                }
                else
                {
                    using (var phBrush = new SolidBrush(Color.FromArgb(52, 58, 72)))
                    using (GraphicsPath ph = DarkTheme.CreateRoundedRectPath(new Rectangle(padX, iconY, iconSz, iconSz), S(5)))
                    {
                        g.FillPath(phBrush, ph);
                    }
                }

                int stickyCount = _activeDefaultSlot == 1 ? app.Slot2Ipv4Tcp.Count : (_activeDefaultSlot == 2 ? app.Slot1Ipv4Tcp.Count : 0);
                int rightX = Width - S(12);

                if (stickyCount > 0)
                {
                    int btnW = S(60);
                    int btnH = S(22);
                    var btnRect = new Rectangle(rightX - btnW, y + (rowH - btnH) / 2, btnW, btnH);
                    _clearBtnRects[index] = btnRect;

                    bool hover = _hoveredClearIndex == index;
                    using (GraphicsPath bp = DarkTheme.CreateRoundedRectPath(btnRect, S(6)))
                    using (var fb = new SolidBrush(hover ? Color.FromArgb(88, 60, 26) : Color.FromArgb(52, 38, 22)))
                    using (var bpPen = new Pen(hover ? DarkTheme.Warning : Color.FromArgb(130, DarkTheme.Warning), 1f))
                    {
                        g.FillPath(fb, bp);
                        g.DrawPath(bpPen, bp);
                    }
                    using (Font bf = DarkTheme.CreateFont(7.5f, FontStyle.Bold))
                    {
                        TextRenderer.DrawText(g, "清旧连接", bf, btnRect, DarkTheme.Warning,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                    rightX = btnRect.Left - S(6);
                }

                string badgeText;
                Color badgeFg, badgeBg, badgeBorder;
                ResolveRouteBadge(app, out badgeText, out badgeFg, out badgeBg, out badgeBorder);

                int pillW = S(62);
                int pillH = S(21);
                var pillRect = new Rectangle(rightX - pillW, y + (rowH - pillH) / 2, pillW, pillH);
                using (GraphicsPath pp = DarkTheme.CreateRoundedRectPath(pillRect, pillH * 0.5f))
                using (var pb = new SolidBrush(badgeBg))
                using (var pPen = new Pen(badgeBorder, 1f))
                {
                    g.FillPath(pb, pp);
                    g.DrawPath(pPen, pp);
                }
                using (Font pf = DarkTheme.CreateFont(7.6f, FontStyle.Bold))
                {
                    TextRenderer.DrawText(g, badgeText, pf, pillRect, badgeFg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }

                int textX = padX + iconSz + S(9);
                int textW = Math.Max(S(60), pillRect.Left - textX - S(6));

                using (Font f1 = DarkTheme.CreateFont(8.7f, FontStyle.Bold))
                using (Font f2 = DarkTheme.CreateFont(7.5f, FontStyle.Regular))
                {
                    TextRenderer.DrawText(g, app.DisplayName, f1, new Rectangle(textX, y + S(6), textW, S(18)), DarkTheme.TextPrimary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                    TextRenderer.DrawText(g, BuildDetailText(app), f2, new Rectangle(textX, y + S(25), textW, S(16)),
                        app.Category == AppRouteCategory.Idle ? DarkTheme.TextMuted : DarkTheme.TextSecondary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                }
            }

            private void ResolveRouteBadge(OpenedAppNetworkInfo app, out string text, out Color fg, out Color bg, out Color border)
            {
                switch (app.Category)
                {
                    case AppRouteCategory.Slot1:
                        text = _settings.Slot1AdapterName;
                        fg = DarkTheme.Blend(_slot1Accent, Color.White, 0.25f);
                        bg = Color.FromArgb(40, _slot1Accent);
                        border = Color.FromArgb(110, _slot1Accent);
                        break;
                    case AppRouteCategory.Slot2:
                        text = _settings.Slot2AdapterName;
                        fg = DarkTheme.Blend(_slot2Accent, Color.White, 0.25f);
                        bg = Color.FromArgb(40, _slot2Accent);
                        border = Color.FromArgb(110, _slot2Accent);
                        break;
                    case AppRouteCategory.Mixed:
                        text = "双线混合";
                        fg = DarkTheme.Warning;
                        bg = Color.FromArgb(52, 40, 22);
                        border = Color.FromArgb(130, DarkTheme.Warning);
                        break;
                    case AppRouteCategory.LocalProxy:
                        text = "本地代理";
                        fg = DarkTheme.DualAccent;
                        bg = Color.FromArgb(26, 44, 62);
                        border = Color.FromArgb(100, DarkTheme.DualAccent);
                        break;
                    case AppRouteCategory.FollowDefault:
                        text = "随默认线";
                        fg = DarkTheme.TextSecondary;
                        bg = Color.FromArgb(42, 47, 58);
                        border = DarkTheme.BorderSubtle;
                        break;
                    default:
                        text = "无连接";
                        fg = DarkTheme.TextMuted;
                        bg = Color.FromArgb(30, 34, 42);
                        border = Color.FromArgb(48, 54, 66);
                        break;
                }
            }

            private string BuildDetailText(OpenedAppNetworkInfo app)
            {
                string s1 = _settings.Slot1AdapterName;
                string s2 = _settings.Slot2AdapterName;
                switch (app.Category)
                {
                    case AppRouteCategory.Mixed: return string.Format("{0} {1} 条 · {2} {3} 条活跃连接", s1, app.Slot1Count, s2, app.Slot2Count);
                    case AppRouteCategory.Slot1: return string.Format("正在走「{0}」· {1} 条活跃连接", s1, app.Slot1Count);
                    case AppRouteCategory.Slot2: return string.Format("正在走「{0}」· {1} 条活跃连接", s2, app.Slot2Count);
                    case AppRouteCategory.LocalProxy: return string.Format("流量发往本机代理 (127.0.0.1 · {0} 条)", app.LoopbackProxyCount);
                    case AppRouteCategory.FollowDefault: return "无绑定源 IP 的 UDP，跟随当前默认路由";
                    default: return string.IsNullOrWhiteSpace(app.WindowTitle) ? "当前无外网活跃连接" : ("暂无外网连接 · " + app.WindowTitle);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    foreach (Bitmap bmp in _iconCache.Values)
                    {
                        if (bmp != null) bmp.Dispose();
                    }
                    _iconCache.Clear();
                }
                base.Dispose(disposing);
            }
        }
    }
}
