using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using NetSwitchTray.Models;

namespace NetSwitchTray.UI
{
    /// <summary>
    /// 方案 1 融合网卡卡片：集「线路状态 + 右上角 Win11 启停拨片开关 + 底部一键切线/设为默认」于一体。
    /// </summary>
    internal sealed class UnifiedAdapterCard : Control
    {
        private readonly float _dpiScale;
        private OperatorLogoKind _logoKind;
        private Color _accentColor;
        private Bitmap _logoBitmap;
        private AdapterState _state;

        private bool _toggleOn;
        private bool _toggleInteractive;
        private bool _toggleHover;

        private string _bottomText = "检测中...";
        private bool _bottomIsPrimaryStatus;
        private bool _bottomClickable;
        private bool _bottomHover;
        private string _speedText = string.Empty;
        private bool _speedActive;

        private Rectangle _toggleHitRect;
        private Rectangle _bottomHitRect;

        public event Action ToggleClicked;
        public event Action PrimaryActionClicked;

        public UnifiedAdapterCard(OperatorLogoKind logoKind, Color accentColor, float dpiScale)
        {
            _logoKind = logoKind;
            _accentColor = accentColor;
            _dpiScale = dpiScale;
            _logoBitmap = TrayIconRenderer.RenderLogoBitmap(logoKind, 48);
            _state = AdapterState.Missing(logoKind == OperatorLogoKind.Telecom ? NetworkSnapshot.TelecomName : NetworkSnapshot.MobileName);

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
        }

        public void UpdateAppearance(OperatorLogoKind logoKind, Color accentColor)
        {
            bool logoChanged = _logoKind != logoKind;
            _logoKind = logoKind;
            _accentColor = accentColor;
            if (logoChanged)
            {
                Bitmap old = _logoBitmap;
                _logoBitmap = TrayIconRenderer.RenderLogoBitmap(logoKind, 48);
                if (old != null) old.Dispose();
            }
            Invalidate();
        }

        public void UpdateState(
            AdapterState state,
            bool toggleInteractive,
            string bottomText,
            bool bottomIsPrimaryStatus,
            bool bottomClickable)
        {
            _state = state;
            _toggleOn = state.Exists && state.IsEnabled;
            _toggleInteractive = toggleInteractive;
            _bottomText = bottomText ?? string.Empty;
            _bottomIsPrimaryStatus = bottomIsPrimaryStatus;
            _bottomClickable = bottomClickable;

            if (!_toggleInteractive) _toggleHover = false;
            if (!_bottomClickable) _bottomHover = false;
            if (!state.IsLinkReady)
            {
                _speedText = string.Empty;
                _speedActive = false;
            }
            UpdateCursor();
            Invalidate();
        }

        public void UpdateLiveSpeed(string speedText, bool isActiveTraffic)
        {
            string next = speedText ?? string.Empty;
            if (_speedText == next && _speedActive == isActiveTraffic) return;
            _speedText = next;
            _speedActive = isActiveTraffic;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool nextToggle = _toggleInteractive && _toggleHitRect.Contains(e.Location);
            bool nextBottom = _bottomClickable && _bottomHitRect.Contains(e.Location);
            if (nextToggle != _toggleHover || nextBottom != _bottomHover)
            {
                _toggleHover = nextToggle;
                _bottomHover = nextBottom;
                UpdateCursor();
                Invalidate();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                _toggleHover = false;
                _bottomHover = false;
                Cursor = Cursors.Default;
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_toggleHover || _bottomHover)
            {
                _toggleHover = false;
                _bottomHover = false;
                UpdateCursor();
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;

            if (_toggleHitRect.Contains(e.Location))
            {
                Action h = ToggleClicked;
                if (h != null) h();
                return;
            }

            if (_bottomClickable && _bottomHitRect.Contains(e.Location))
            {
                Action h = PrimaryActionClicked;
                if (h != null) h();
            }
        }

        private void UpdateCursor()
        {
            Cursor = (_toggleHover || _bottomHover) ? Cursors.Hand : Cursors.Default;
        }

        private int S(int px)
        {
            return DarkTheme.Scale(px, _dpiScale);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color bg = _bottomIsPrimaryStatus
                ? DarkTheme.Blend(DarkTheme.CardBg, _accentColor, 0.085f)
                : DarkTheme.CardBg;
            Color border = _bottomIsPrimaryStatus
                ? Color.FromArgb(145, _accentColor)
                : (_toggleOn ? Color.FromArgb(72, _accentColor) : DarkTheme.BorderSubtle);

            var cardRect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath cardPath = DarkTheme.CreateRoundedRectPath(cardRect, S(10)))
            using (var bgBrush = new SolidBrush(bg))
            using (var borderPen = new Pen(border, 1f))
            {
                g.FillPath(bgBrush, cardPath);
                g.DrawPath(borderPen, cardPath);
            }

            int padX = S(12);
            int padTop = S(11);
            int logoSz = S(22);

            // 左侧运营商徽章 + 网卡名
            if (_logoBitmap != null)
            {
                g.DrawImage(_logoBitmap, new Rectangle(padX, padTop, logoSz, logoSz));
            }

            // 右上角 Win11 拨片开关
            int swW = S(36);
            int swH = S(19);
            int swX = Width - padX - swW;
            int swY = padTop + (logoSz - swH) / 2;
            _toggleHitRect = new Rectangle(swX - S(4), swY - S(4), swW + S(8), swH + S(8));
            DrawToggleSwitch(g, new Rectangle(swX, swY, swW, swH));

            int nameX = padX + logoSz + S(8);
            int nameW = Math.Max(S(40), swX - nameX - S(6));
            using (Font nameFont = DarkTheme.CreateFont(10.0f, FontStyle.Bold))
            {
                TextRenderer.DrawText(
                    g,
                    _state.Name,
                    nameFont,
                    new Rectangle(nameX, padTop - S(1), nameW, logoSz + S(2)),
                    _toggleOn ? DarkTheme.TextPrimary : DarkTheme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }

            // 中段单行状态遥测（左：IP · 跃点，右：实时网速）
            string metaText = BuildMetaText();
            int metaY = padTop + logoSz + S(8);
            int metaH = S(18);
            int availW = Width - padX * 2;
            int speedW = 0;

            using (Font metaFont = DarkTheme.CreateFont(8.2f, FontStyle.Regular))
            {
                if (_state.IsLinkReady && !string.IsNullOrEmpty(_speedText))
                {
                    using (Font speedFont = DarkTheme.CreateFont(7.8f, _speedActive ? FontStyle.Bold : FontStyle.Regular))
                    {
                        speedW = TextRenderer.MeasureText(_speedText, speedFont, Size.Empty, TextFormatFlags.NoPadding).Width + S(4);
                        var speedRect = new Rectangle(Width - padX - speedW, metaY, speedW, metaH);
                        Color speedColor = _speedActive
                            ? DarkTheme.Blend(_accentColor, Color.White, 0.30f)
                            : DarkTheme.TextMuted;
                        TextRenderer.DrawText(
                            g,
                            _speedText,
                            speedFont,
                            speedRect,
                            speedColor,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                    availW = Math.Max(S(60), availW - speedW - S(4));
                }

                TextRenderer.DrawText(
                    g,
                    metaText,
                    metaFont,
                    new Rectangle(padX, metaY, availW, metaH),
                    _state.IsLinkReady ? DarkTheme.TextSecondary : DarkTheme.TextMuted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }

            // 底部全宽操作/状态胶囊
            int btnH = S(27);
            int btnY = Height - S(11) - btnH;
            var btnRect = new Rectangle(padX, btnY, Width - padX * 2, btnH);
            _bottomHitRect = btnRect;

            Color pillFill;
            Color pillBorder;
            Color pillText;

            if (_bottomIsPrimaryStatus)
            {
                pillFill = Color.FromArgb(42, _accentColor);
                pillBorder = Color.FromArgb(105, _accentColor);
                pillText = DarkTheme.Blend(_accentColor, Color.White, 0.25f);
            }
            else if (_bottomClickable)
            {
                pillFill = _bottomHover
                    ? Color.FromArgb(46, _accentColor)
                    : Color.FromArgb(34, 39, 49);
                pillBorder = _bottomHover
                    ? Color.FromArgb(145, _accentColor)
                    : DarkTheme.BorderSubtle;
                pillText = _bottomHover
                    ? DarkTheme.Blend(_accentColor, Color.White, 0.2f)
                    : DarkTheme.TextPrimary;
            }
            else
            {
                pillFill = Color.FromArgb(28, 32, 40);
                pillBorder = Color.FromArgb(45, 51, 63);
                pillText = DarkTheme.TextMuted;
            }

            using (GraphicsPath pillPath = DarkTheme.CreateRoundedRectPath(btnRect, S(7)))
            using (var fillBrush = new SolidBrush(pillFill))
            using (var borderPen = new Pen(pillBorder, 1f))
            {
                g.FillPath(fillBrush, pillPath);
                g.DrawPath(borderPen, pillPath);
            }

            using (Font btnFont = DarkTheme.CreateFont(8.3f, _bottomIsPrimaryStatus || _bottomHover ? FontStyle.Bold : FontStyle.Regular))
            {
                TextRenderer.DrawText(
                    g,
                    _bottomText,
                    btnFont,
                    btnRect,
                    pillText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }

        private void DrawToggleSwitch(Graphics g, Rectangle rect)
        {
            Color trackFill;
            Color trackBorder;
            if (_toggleOn)
            {
                Color baseAccent = _toggleHover ? DarkTheme.Blend(_accentColor, Color.White, 0.14f) : _accentColor;
                trackFill = _toggleInteractive ? baseAccent : Color.FromArgb(125, _accentColor);
                trackBorder = trackFill;
            }
            else
            {
                trackFill = _toggleHover ? Color.FromArgb(56, 63, 76) : Color.FromArgb(40, 46, 56);
                trackBorder = _toggleHover ? Color.FromArgb(100, 112, 130) : Color.FromArgb(68, 76, 90);
            }

            float radius = rect.Height * 0.5f;
            using (GraphicsPath trackPath = DarkTheme.CreateRoundedRectPath(rect, radius))
            using (var trackBrush = new SolidBrush(trackFill))
            using (var borderPen = new Pen(trackBorder, 1f))
            {
                g.FillPath(trackBrush, trackPath);
                g.DrawPath(borderPen, trackPath);
            }

            int pad = S(3);
            int knobSz = rect.Height - pad * 2;
            int knobX = _toggleOn ? (rect.Right - pad - knobSz) : (rect.X + pad);
            int knobY = rect.Y + pad;
            Color knobColor = _toggleOn
                ? Color.White
                : (_toggleHover ? Color.FromArgb(220, 228, 240) : Color.FromArgb(165, 174, 190));

            using (var knobBrush = new SolidBrush(knobColor))
            {
                g.FillEllipse(knobBrush, knobX, knobY, knobSz, knobSz);
            }
        }

        private string BuildMetaText()
        {
            if (!_state.Exists) return "未找到此网络适配器";
            if (!_state.IsEnabled) return "网卡已停用";
            if (!_state.IsLinkReady) return "已启用 · 等待链路就绪";

            string ip = string.IsNullOrWhiteSpace(_state.PrimaryIp) ? "无 IPv4" : _state.PrimaryIp;
            if (_state.DefaultRouteMetric.HasValue)
            {
                return string.Format("{0} · 跃点 {1}", ip, _state.DefaultRouteMetric.Value);
            }
            return ip + " · 已连接";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _logoBitmap != null)
            {
                _logoBitmap.Dispose();
                _logoBitmap = null;
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 紧贴双卡片下方的原地公网出口信息条（点击查出口原地更新，窗口零跳动；点击结果可复制公网 IP）。
    /// </summary>
    internal sealed class DarkIpStatusStrip : Control
    {
        private readonly float _dpiScale;
        private string _statusText = "点击右侧「查出口」探测公网 IP 与延迟";
        private string _buttonText = "查出口";
        private Color _dotColor = DarkTheme.TextMuted;
        private Color _textColor = DarkTheme.TextSecondary;
        private bool _canCopy;
        private bool _isProbing;
        private bool _btnHover;
        private bool _textHover;
        private Rectangle _btnRect;
        private Rectangle _textRect;

        public event Action ProbeClicked;
        public event Action CopyIpClicked;

        public DarkIpStatusStrip(float dpiScale)
        {
            _dpiScale = dpiScale;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
        }

        public void SetIdle(string hintText = null)
        {
            _isProbing = false;
            _canCopy = false;
            _dotColor = DarkTheme.TextMuted;
            _textColor = DarkTheme.TextSecondary;
            _statusText = string.IsNullOrWhiteSpace(hintText) ? "点击右侧「查出口」探测公网 IP 与延迟" : hintText;
            _buttonText = "查出口";
            Invalidate();
        }

        public void SetProbing()
        {
            _isProbing = true;
            _canCopy = false;
            _dotColor = DarkTheme.DualAccent;
            _textColor = DarkTheme.DualAccent;
            _statusText = "正在探测公网出口 IP、归属地与线路延迟...";
            _buttonText = "探测中";
            Invalidate();
        }

        public void SetResult(bool success, string summaryText, bool canCopy)
        {
            _isProbing = false;
            _canCopy = success && canCopy;
            _dotColor = success ? DarkTheme.Success : DarkTheme.Warning;
            _textColor = success ? Color.FromArgb(165, 224, 255) : DarkTheme.Warning;
            _statusText = summaryText ?? string.Empty;
            _buttonText = "重测";
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool nextBtn = !_isProbing && _btnRect.Contains(e.Location);
            bool nextText = _canCopy && _textRect.Contains(e.Location);
            if (nextBtn != _btnHover || nextText != _textHover)
            {
                _btnHover = nextBtn;
                _textHover = nextText;
                Cursor = (_btnHover || _textHover) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                _btnHover = false;
                _textHover = false;
                Cursor = Cursors.Default;
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_btnHover || _textHover)
            {
                _btnHover = false;
                _textHover = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;

            if (!_isProbing && _btnRect.Contains(e.Location))
            {
                Action h = ProbeClicked;
                if (h != null) h();
                return;
            }

            if (_canCopy && _textRect.Contains(e.Location))
            {
                Action h = CopyIpClicked;
                if (h != null) h();
            }
        }

        private int S(int px)
        {
            return DarkTheme.Scale(px, _dpiScale);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = DarkTheme.CreateRoundedRectPath(rect, S(8)))
            using (var bgBrush = new SolidBrush(Color.FromArgb(24, 29, 38)))
            using (var borderPen = new Pen(Color.FromArgb(44, 53, 68), 1f))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
            }

            int padX = S(11);
            int dotSz = S(6);
            int dotY = (Height - dotSz) / 2;
            using (var dotBrush = new SolidBrush(_dotColor))
            {
                g.FillEllipse(dotBrush, padX, dotY, dotSz, dotSz);
            }

            int btnW = S(56);
            int btnH = Height - S(10);
            _btnRect = new Rectangle(Width - S(6) - btnW, S(5), btnW, btnH);

            Color btnFill = _isProbing
                ? Color.FromArgb(28, 34, 44)
                : (_btnHover ? Color.FromArgb(46, 56, 72) : Color.FromArgb(34, 40, 52));
            Color btnBorder = _btnHover ? Color.FromArgb(95, DarkTheme.DualAccent) : Color.FromArgb(54, 64, 80);
            Color btnFg = _isProbing ? DarkTheme.DualAccent : (_btnHover ? DarkTheme.TextPrimary : DarkTheme.TextSecondary);

            using (GraphicsPath btnPath = DarkTheme.CreateRoundedRectPath(_btnRect, S(6)))
            using (var bBrush = new SolidBrush(btnFill))
            using (var bPen = new Pen(btnBorder, 1f))
            {
                g.FillPath(bBrush, btnPath);
                g.DrawPath(bPen, btnPath);
            }

            using (Font btnFont = DarkTheme.CreateFont(8.0f, FontStyle.Regular))
            {
                TextRenderer.DrawText(
                    g,
                    _buttonText,
                    btnFont,
                    _btnRect,
                    btnFg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            int textX = padX + dotSz + S(8);
            int textW = Math.Max(S(40), _btnRect.Left - textX - S(8));
            _textRect = new Rectangle(textX, 0, textW, Height);

            using (Font textFont = DarkTheme.CreateFont(8.2f, _textHover ? FontStyle.Underline : FontStyle.Regular))
            {
                TextRenderer.DrawText(
                    g,
                    _statusText,
                    textFont,
                    _textRect,
                    _textColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>
    /// 方案 3 Win11 控制中心风格 2x2 快捷控制磁贴（支持右侧独立 ⚙ 配置按钮）。
    /// </summary>
    internal sealed class DarkQuickTile : Control
    {
        private readonly float _dpiScale;
        private readonly bool _hasSettingsButton;
        private Color _accentColor;
        private string _title;
        private string _subtitle;
        private bool _isActive;
        private bool _bodyHover;
        private bool _gearHover;
        private Rectangle _gearRect;

        public event Action TileClicked;
        public event Action SettingsClicked;

        public DarkQuickTile(string title, string subtitle, Color accentColor, float dpiScale, bool hasSettingsButton = false)
        {
            _title = title ?? string.Empty;
            _subtitle = subtitle ?? string.Empty;
            _accentColor = accentColor;
            _dpiScale = dpiScale;
            _hasSettingsButton = hasSettingsButton;

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
        }

        public bool IsActive
        {
            get { return _isActive; }
        }

        public void UpdateTile(bool isActive, string title, string subtitle, Color? accentOverride = null)
        {
            _isActive = isActive;
            if (title != null) _title = title;
            if (subtitle != null) _subtitle = subtitle;
            if (accentOverride.HasValue) _accentColor = accentOverride.Value;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool nextGear = _hasSettingsButton && _gearRect.Contains(e.Location);
            bool nextBody = !nextGear && ClientRectangle.Contains(e.Location);
            if (nextGear != _gearHover || nextBody != _bodyHover)
            {
                _gearHover = nextGear;
                _bodyHover = nextBody;
                Cursor = (_gearHover || _bodyHover) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                _gearHover = false;
                _bodyHover = false;
                Cursor = Cursors.Default;
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_gearHover || _bodyHover)
            {
                _gearHover = false;
                _bodyHover = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;

            if (_hasSettingsButton && _gearRect.Contains(e.Location))
            {
                Action h = SettingsClicked;
                if (h != null) h();
                return;
            }

            Action tileH = TileClicked;
            if (tileH != null) tileH();
        }

        private int S(int px)
        {
            return DarkTheme.Scale(px, _dpiScale);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color bg;
            Color border;
            if (_isActive)
            {
                bg = DarkTheme.Blend(DarkTheme.CardBg, _accentColor, _bodyHover ? 0.17f : 0.12f);
                border = Color.FromArgb(_bodyHover ? 165 : 120, _accentColor);
            }
            else
            {
                bg = _bodyHover ? DarkTheme.ControlHoverBg : DarkTheme.CardBg;
                border = _bodyHover ? Color.FromArgb(72, 82, 98) : DarkTheme.BorderSubtle;
            }

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = DarkTheme.CreateRoundedRectPath(rect, S(10)))
            using (var bgBrush = new SolidBrush(bg))
            using (var borderPen = new Pen(border, 1f))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
            }

            int padX = S(12);
            int rightReserve = S(22);

            if (_hasSettingsButton)
            {
                int gearW = S(30);
                _gearRect = new Rectangle(Width - gearW - S(4), S(4), gearW, Height - S(8));
                rightReserve = gearW + S(12);

                // 分隔线
                int divX = _gearRect.Left - S(2);
                using (var divPen = new Pen(Color.FromArgb(_isActive ? 55 : 42, 255, 255, 255), 1f))
                {
                    g.DrawLine(divPen, divX, S(12), divX, Height - S(12));
                }

                if (_gearHover)
                {
                    using (GraphicsPath gp = DarkTheme.CreateRoundedRectPath(_gearRect, S(6)))
                    using (var gb = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
                    {
                        g.FillPath(gb, gp);
                    }
                }

                using (Font gearFont = DarkTheme.CreateFont(9.5f, FontStyle.Regular))
                {
                    TextRenderer.DrawText(
                        g,
                        "⚙",
                        gearFont,
                        _gearRect,
                        _gearHover ? DarkTheme.TextPrimary : (_isActive ? DarkTheme.Blend(_accentColor, Color.White, 0.3f) : DarkTheme.TextSecondary),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
            else
            {
                // 右侧状态圆点
                int dotSz = S(7);
                int dotX = Width - S(12) - dotSz;
                int dotY = S(13);
                Color dotColor = _isActive ? _accentColor : Color.FromArgb(72, 82, 98);
                using (var dotBrush = new SolidBrush(dotColor))
                {
                    g.FillEllipse(dotBrush, dotX, dotY, dotSz, dotSz);
                }
            }

            int textW = Math.Max(S(50), Width - padX - rightReserve);
            int titleH = S(18);
            int subH = S(16);
            int totalH = titleH + S(2) + subH;
            int topY = (Height - totalH) / 2;

            Color titleColor = _isActive
                ? DarkTheme.Blend(_accentColor, Color.White, 0.42f)
                : DarkTheme.TextPrimary;
            Color subColor = _isActive
                ? DarkTheme.TextSecondary
                : DarkTheme.TextMuted;

            using (Font titleFont = DarkTheme.CreateFont(9.0f, FontStyle.Bold))
            using (Font subFont = DarkTheme.CreateFont(7.7f, FontStyle.Regular))
            {
                TextRenderer.DrawText(
                    g,
                    _title,
                    titleFont,
                    new Rectangle(padX, topY, textW, titleH),
                    titleColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                TextRenderer.DrawText(
                    g,
                    _subtitle,
                    subFont,
                    new Rectangle(padX, topY + titleH + S(2), textW, subH),
                    subColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>
    /// 一级分段导航切换条（控制台 / 应用走线 / 日志 / 设置），纯自绘零闪烁。
    /// </summary>
    internal sealed class SegmentedNavBar : Control
    {
        private readonly string[] _labels;
        private readonly float _dpiScale;
        private int _selectedIndex;
        private int _hoveredIndex = -1;

        public event Action<int> SelectedIndexChanged;

        public SegmentedNavBar(string[] labels, float dpiScale)
        {
            _labels = labels ?? new string[0];
            _dpiScale = dpiScale;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
        }

        public int SelectedIndex
        {
            get { return _selectedIndex; }
            set
            {
                if (value < 0 || value >= _labels.Length || value == _selectedIndex) return;
                _selectedIndex = value;
                Invalidate();
                Action<int> h = SelectedIndexChanged;
                if (h != null) h(_selectedIndex);
            }
        }

        public void SetSelectedSilent(int index)
        {
            if (index < 0 || index >= _labels.Length) return;
            if (_selectedIndex != index)
            {
                _selectedIndex = index;
                Invalidate();
            }
        }

        private int S(int px)
        {
            return DarkTheme.Scale(px, _dpiScale);
        }

        private int HitTestSegment(Point pt)
        {
            if (_labels.Length == 0 || Width <= 0) return -1;
            int pad = S(3);
            int innerW = Width - pad * 2;
            if (innerW <= 0) return -1;
            int idx = (pt.X - pad) * _labels.Length / innerW;
            if (idx < 0) idx = 0;
            if (idx >= _labels.Length) idx = _labels.Length - 1;
            return idx;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitTestSegment(e.Location);
            if (idx != _hoveredIndex)
            {
                _hoveredIndex = idx;
                Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoveredIndex != -1)
            {
                _hoveredIndex = -1;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                _hoveredIndex = -1;
                Cursor = Cursors.Default;
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = HitTestSegment(e.Location);
            if (idx >= 0) SelectedIndex = idx;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var outer = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath outerPath = DarkTheme.CreateRoundedRectPath(outer, S(9)))
            using (var bgBrush = new SolidBrush(Color.FromArgb(20, 22, 27)))
            using (var borderPen = new Pen(Color.FromArgb(42, 47, 58), 1f))
            {
                g.FillPath(bgBrush, outerPath);
                g.DrawPath(borderPen, outerPath);
            }

            if (_labels.Length == 0) return;

            int pad = S(3);
            int gap = S(3);
            float segW = (Width - pad * 2 - gap * (_labels.Length - 1)) / (float)_labels.Length;
            int segH = Height - pad * 2;

            for (int i = 0; i < _labels.Length; i++)
            {
                float x = pad + i * (segW + gap);
                var segRect = new RectangleF(x, pad, segW, segH);
                bool active = i == _selectedIndex;
                bool hover = i == _hoveredIndex && !active;

                if (active || hover)
                {
                    Color fill = active ? Color.FromArgb(38, 50, 68) : Color.FromArgb(30, 34, 43);
                    Color border = active ? Color.FromArgb(95, DarkTheme.DualAccent) : Color.Transparent;
                    using (GraphicsPath sp = DarkTheme.CreateRoundedRectPath(segRect, S(6)))
                    using (var fb = new SolidBrush(fill))
                    {
                        g.FillPath(fb, sp);
                        if (active)
                        {
                            using (var bp = new Pen(border, 1f))
                            {
                                g.DrawPath(bp, sp);
                            }
                        }
                    }
                }

                Color fg = active ? Color.White : (hover ? DarkTheme.TextPrimary : DarkTheme.TextSecondary);
                using (Font f = DarkTheme.CreateFont(8.5f, active ? FontStyle.Bold : FontStyle.Regular))
                {
                    TextRenderer.DrawText(
                        g,
                        _labels[i],
                        f,
                        Rectangle.Round(segRect),
                        fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
        }
    }
}
