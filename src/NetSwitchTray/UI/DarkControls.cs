using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using NetSwitchTray.Models;

namespace NetSwitchTray.UI
{
    /// <summary>
    /// Windows 11 深色圆角卡片容器（自动适配高 DPI）。
    /// </summary>
    internal sealed class DarkCardPanel : Panel
    {
        private Color _fillColor = DarkTheme.CardBg;

        public float CornerRadius { get; set; }
        public Color BorderColor { get; set; }

        public Color FillColor
        {
            get { return _fillColor; }
            set
            {
                _fillColor = value;
                BackColor = value;
                Invalidate();
            }
        }

        public DarkCardPanel()
        {
            CornerRadius = 10f;
            BorderColor = DarkTheme.BorderSubtle;

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            BackColor = _fillColor;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : DarkTheme.WindowBg);

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = DarkTheme.CreateRoundedRectPath(rect, DarkTheme.ScaleF(CornerRadius, s)))
            using (var fillBrush = new SolidBrush(FillColor))
            using (var borderPen = new Pen(BorderColor, Math.Max(1f, s)))
            {
                g.FillPath(fillBrush, path);
                g.DrawPath(borderPen, path);
            }
        }
    }

    /// <summary>
    /// 圆角胶囊标签（用于版本徽标与顶部状态胶囊）。
    /// </summary>
    internal sealed class DarkPillLabel : Control
    {
        private Color _pillBg;
        private Color _pillFg;
        private Color _pillBorder;
        private float _fontSize;
        private FontStyle _fontStyle;

        public DarkPillLabel(string text, float fontSize, FontStyle fontStyle, Color fg, Color bg, Color border)
        {
            Text = text;
            _fontSize = fontSize;
            _fontStyle = fontStyle;
            _pillFg = fg;
            _pillBg = bg;
            _pillBorder = border;

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
        }

        public void SetAppearance(string text, Color fg, Color bg, Color border)
        {
            Text = text;
            _pillFg = fg;
            _pillBg = bg;
            _pillBorder = border;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : DarkTheme.WindowBg);

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float radius = Height * 0.45f;
            using (GraphicsPath path = DarkTheme.CreateRoundedRectPath(rect, radius))
            using (var bgBrush = new SolidBrush(_pillBg))
            using (var borderPen = new Pen(_pillBorder, Math.Max(1f, s * 0.9f)))
            using (Font font = DarkTheme.CreateFont(_fontSize, _fontStyle))
            {
                g.FillPath(bgBrush, path);
                if (_pillBorder.A > 0)
                {
                    g.DrawPath(borderPen, path);
                }

                TextRenderer.DrawText(
                    g,
                    Text,
                    font,
                    new Rectangle(0, 0, Width, Height),
                    _pillFg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>
    /// 轻量深色圆角辅助按钮（用于顶部「刷新」及横幅「重新检测」）。
    /// </summary>
    internal sealed class DarkSmallButton : Control
    {
        private bool _hovered;
        private bool _pressed;
        private Color _normalBg;
        private Color _hoverBg;
        private Color _fgColor;
        private Color _borderColor;

        public Color? HoverFgColor { get; set; }

        public DarkSmallButton(string text, Color normalBg, Color hoverBg, Color fgColor, Color borderColor)
        {
            Text = text;
            _normalBg = normalBg;
            _hoverBg = hoverBg;
            _fgColor = fgColor;
            _borderColor = borderColor;

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        public void SetStyleColors(string text, Color normalBg, Color hoverBg, Color fgColor, Color borderColor)
        {
            Text = text;
            _normalBg = normalBg;
            _hoverBg = hoverBg;
            _fgColor = fgColor;
            _borderColor = borderColor;
            Invalidate();
        }

        public void ResetVisualState()
        {
            if (_hovered || _pressed)
            {
                _hovered = false;
                _pressed = false;
                Invalidate();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                _hovered = false;
                _pressed = false;
            }
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            if (!Enabled)
            {
                _hovered = false;
                _pressed = false;
            }
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (Enabled) { _hovered = true; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (Enabled && e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (_pressed) { _pressed = false; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            DarkCardPanel parentCard = Parent as DarkCardPanel;
            Color parentBg = parentCard != null ? parentCard.FillColor : (Parent != null ? Parent.BackColor : DarkTheme.WindowBg);
            g.Clear(parentBg);

            Color fill = !Enabled ? DarkTheme.ControlDisabledBg : (_pressed ? DarkTheme.ControlPressedBg : (_hovered ? _hoverBg : _normalBg));
            Color fg = !Enabled ? DarkTheme.TextDisabled : ((_hovered && HoverFgColor.HasValue) ? HoverFgColor.Value : _fgColor);
            Color border = Enabled ? _borderColor : DarkTheme.BorderDisabled;

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = DarkTheme.CreateRoundedRectPath(rect, DarkTheme.ScaleF(7f, s)))
            using (var bgBrush = new SolidBrush(fill))
            using (var borderPen = new Pen(border, Math.Max(1f, s * 0.9f)))
            using (Font font = DarkTheme.CreateFont(8.4f, FontStyle.Regular))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
                TextRenderer.DrawText(
                    g,
                    Text,
                    font,
                    new Rectangle(0, 0, Width, Height),
                    fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>
    /// 深色自定义复选行（按 DPI 自动居中排版，主副标题清晰不拥挤）。
    /// </summary>
    internal sealed class DarkCheckBoxRow : Control
    {
        private bool _checked;
        private bool _hovered;
        private string _title;
        private string _subtitle;

        public int RightReservedWidth { get; set; }
        public event EventHandler CheckedChanged;

        public DarkCheckBoxRow(string title, string subtitle)
        {
            _title = title;
            _subtitle = subtitle;

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);

            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                EventHandler handler = CheckedChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        public void SetCheckedSilent(bool value)
        {
            if (_checked == value) return;
            _checked = value;
            Invalidate();
        }

        public string Title
        {
            get { return _title; }
            set
            {
                if (_title == value) return;
                _title = value;
                Invalidate();
            }
        }

        public string Subtitle
        {
            get { return _subtitle; }
            set
            {
                if (_subtitle == value) return;
                _subtitle = value;
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (Enabled) Checked = !Checked;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
            {
                Checked = !Checked;
                e.Handled = true;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            DarkCardPanel parentCard = Parent as DarkCardPanel;
            Color parentFill = parentCard != null
                ? parentCard.FillColor
                : (Parent != null ? Parent.BackColor : DarkTheme.CardBg);
            g.Clear(parentFill);

            if (_hovered && Enabled)
            {
                float hoverW = RightReservedWidth > 0
                    ? Math.Max(20f, Width - RightReservedWidth - DarkTheme.ScaleF(2f, s))
                    : Width - 2f;
                using (GraphicsPath hoverPath = DarkTheme.CreateRoundedRectPath(
                    new RectangleF(1f, 1f, hoverW, Height - 2f), DarkTheme.ScaleF(7f, s)))
                using (var hoverBrush = new SolidBrush(Color.FromArgb(45, 49, 59)))
                {
                    g.FillPath(hoverBrush, hoverPath);
                }
            }

            int boxSize = DarkTheme.Scale(18, s);
            int boxX = DarkTheme.Scale(10, s);
            int boxY = (Height - boxSize) / 2;
            var boxRect = new RectangleF(boxX, boxY, boxSize, boxSize);

            using (GraphicsPath boxPath = DarkTheme.CreateRoundedRectPath(boxRect, DarkTheme.ScaleF(4.5f, s)))
            {
                if (_checked)
                {
                    using (var fillBrush = new SolidBrush(DarkTheme.DualAccent))
                    using (var checkPen = new Pen(Color.FromArgb(18, 22, 28), Math.Max(2f, 2.1f * s)))
                    {
                        g.FillPath(fillBrush, boxPath);
                        checkPen.StartCap = LineCap.Round;
                        checkPen.EndCap = LineCap.Round;
                        checkPen.LineJoin = LineJoin.Round;
                        g.DrawLines(checkPen, new PointF[]
                        {
                            new PointF(boxX + boxSize * 0.23f, boxY + boxSize * 0.51f),
                            new PointF(boxX + boxSize * 0.42f, boxY + boxSize * 0.71f),
                            new PointF(boxX + boxSize * 0.77f, boxY + boxSize * 0.31f)
                        });
                    }
                }
                else
                {
                    using (var bgBrush = new SolidBrush(Color.FromArgb(30, 33, 40)))
                    using (var borderPen = new Pen(_hovered ? DarkTheme.TextSecondary : DarkTheme.BorderSubtle, Math.Max(1.2f, 1.3f * s)))
                    {
                        g.FillPath(bgBrush, boxPath);
                        g.DrawPath(borderPen, boxPath);
                    }
                }
            }

            int textLeft = boxX + boxSize + DarkTheme.Scale(11, s);
            int textWidth = Math.Max(40, Width - textLeft - DarkTheme.Scale(10, s) - RightReservedWidth);

            using (Font titleFont = DarkTheme.CreateFont(9.2f, FontStyle.Regular))
            using (Font subFont = DarkTheme.CreateFont(7.9f, FontStyle.Regular))
            {
                Size titleSize = TextRenderer.MeasureText(g, _title, titleFont, Size.Empty, TextFormatFlags.NoPadding);
                Size subSize = TextRenderer.MeasureText(g, _subtitle, subFont, Size.Empty, TextFormatFlags.NoPadding);
                int gap = DarkTheme.Scale(4, s);
                int totalH = titleSize.Height + gap + subSize.Height;
                int topY = Math.Max(DarkTheme.Scale(6, s), (Height - totalH) / 2);

                TextRenderer.DrawText(
                    g,
                    _title,
                    titleFont,
                    new Rectangle(textLeft, topY, textWidth, titleSize.Height + DarkTheme.Scale(2, s)),
                    DarkTheme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                TextRenderer.DrawText(
                    g,
                    _subtitle,
                    subFont,
                    new Rectangle(textLeft, topY + titleSize.Height + gap, textWidth, subSize.Height + DarkTheme.Scale(2, s)),
                    DarkTheme.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }
    }

    /// <summary>
    /// Windows 11 深色自定义时间选择器（点击弹出深色时/分调节面板，支持点击步进、滚轮与快捷分钟）。
    /// </summary>
    internal sealed class DarkTimePicker : Control
    {
        private int _hour;
        private int _minute;
        private bool _hovered;
        private ToolStripDropDown _popup;

        public event EventHandler TimeChanged;

        public int Hour { get { return _hour; } }
        public int Minute { get { return _minute; } }

        public DarkTimePicker(int hour, int minute)
        {
            _hour = Clamp(hour, 0, 23);
            _minute = Clamp(minute, 0, 59);

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);

            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public void SetTimeSilent(int hour, int minute)
        {
            _hour = Clamp(hour, 0, 23);
            _minute = Clamp(minute, 0, 59);
            Invalidate();
        }

        public void SetTime(int hour, int minute)
        {
            int nextH = Clamp(hour, 0, 23);
            int nextM = Clamp(minute, 0, 59);
            if (_hour == nextH && _minute == nextM) return;

            _hour = nextH;
            _minute = nextM;
            Invalidate();
            EventHandler handler = TimeChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (Enabled)
            {
                ShowTimePopup();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            DarkCardPanel parentCard = Parent as DarkCardPanel;
            Color parentBg = parentCard != null ? parentCard.FillColor : (Parent != null ? Parent.BackColor : DarkTheme.CardBg);
            g.Clear(parentBg);

            Color fill = _hovered ? DarkTheme.ControlHoverBg : Color.FromArgb(26, 29, 36);
            Color border = _hovered ? Color.FromArgb(170, DarkTheme.DualAccent) : DarkTheme.BorderSubtle;

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = DarkTheme.CreateRoundedRectPath(rect, DarkTheme.ScaleF(7f, s)))
            using (var bgBrush = new SolidBrush(fill))
            using (var borderPen = new Pen(border, Math.Max(1f, s)))
            using (var timeFont = new Font("Consolas", 9.5f, FontStyle.Bold, GraphicsUnit.Point))
            using (Font arrowFont = DarkTheme.CreateFont(7.2f))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);

                string text = string.Format("{0:00}:{1:00}", _hour, _minute);
                int arrowW = DarkTheme.Scale(14, s);
                TextRenderer.DrawText(
                    g,
                    text,
                    timeFont,
                    new Rectangle(DarkTheme.Scale(6, s), 0, Width - arrowW - DarkTheme.Scale(6, s), Height),
                    DarkTheme.TextPrimary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                TextRenderer.DrawText(
                    g,
                    "▾",
                    arrowFont,
                    new Rectangle(Width - arrowW - DarkTheme.Scale(3, s), 0, arrowW, Height),
                    DarkTheme.TextSecondary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        private void ShowTimePopup()
        {
            if (_popup != null && _popup.Visible)
            {
                _popup.Close();
                return;
            }

            float s = 1f;
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    s = Math.Max(1f, g.DpiX / 96f);
                }
            }
            catch
            {
            }

            int editHour = _hour;
            int editMin = _minute;

            int panelW = DarkTheme.Scale(210, s);
            int colW = DarkTheme.Scale(64, s);
            int stepH = DarkTheme.Scale(24, s);
            int valH = DarkTheme.Scale(34, s);
            int leftColX = DarkTheme.Scale(26, s);
            int rightColX = panelW - DarkTheme.Scale(26, s) - colW;
            int spinnerTop = DarkTheme.Scale(34, s);
            int quickY = spinnerTop + stepH * 2 + valH + DarkTheme.Scale(8, s);
            int quickH = DarkTheme.Scale(22, s);
            int okY = quickY + quickH + DarkTheme.Scale(8, s);
            int okH = DarkTheme.Scale(28, s);
            int panelH = okY + okH + DarkTheme.Scale(12, s);

            Font titleFont = DarkTheme.CreateFont(8f);
            var numFont = new Font("Consolas", 14f, FontStyle.Bold, GraphicsUnit.Point);

            var panel = new Panel
            {
                Size = new Size(panelW, panelH),
                BackColor = Color.FromArgb(32, 35, 42),
                Padding = Padding.Empty
            };

            var titleLbl = new Label
            {
                Text = "设置每日切换时间（24 小时制）",
                Location = new Point(DarkTheme.Scale(12, s), DarkTheme.Scale(10, s)),
                Size = new Size(panelW - DarkTheme.Scale(24, s), DarkTheme.Scale(18, s)),
                Font = titleFont,
                ForeColor = DarkTheme.TextSecondary
            };

            var lblHour = new Label
            {
                Text = editHour.ToString("00"),
                Location = new Point(leftColX, spinnerTop + stepH),
                Size = new Size(colW, valH),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = numFont,
                ForeColor = DarkTheme.TextPrimary,
                BackColor = Color.FromArgb(22, 24, 30)
            };

            var lblMin = new Label
            {
                Text = editMin.ToString("00"),
                Location = new Point(rightColX, spinnerTop + stepH),
                Size = new Size(colW, valH),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = numFont,
                ForeColor = DarkTheme.TextPrimary,
                BackColor = Color.FromArgb(22, 24, 30)
            };

            var lblColon = new Label
            {
                Text = ":",
                Location = new Point(leftColX + colW, spinnerTop + stepH),
                Size = new Size(rightColX - (leftColX + colW), valH),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = numFont,
                ForeColor = DarkTheme.TextSecondary
            };

            Action refreshLabels = () =>
            {
                lblHour.Text = editHour.ToString("00");
                lblMin.Text = editMin.ToString("00");
            };

            var btnHourUp = new DarkSmallButton("▲", DarkTheme.CardElevatedBg, DarkTheme.ControlHoverBg, DarkTheme.TextPrimary, DarkTheme.BorderSubtle)
            {
                Location = new Point(leftColX, spinnerTop),
                Size = new Size(colW, stepH)
            };
            btnHourUp.Click += (sender, args) => { editHour = (editHour + 1) % 24; refreshLabels(); };

            var btnHourDown = new DarkSmallButton("▼", DarkTheme.CardElevatedBg, DarkTheme.ControlHoverBg, DarkTheme.TextPrimary, DarkTheme.BorderSubtle)
            {
                Location = new Point(leftColX, spinnerTop + stepH + valH),
                Size = new Size(colW, stepH)
            };
            btnHourDown.Click += (sender, args) => { editHour = (editHour + 23) % 24; refreshLabels(); };

            var btnMinUp = new DarkSmallButton("▲", DarkTheme.CardElevatedBg, DarkTheme.ControlHoverBg, DarkTheme.TextPrimary, DarkTheme.BorderSubtle)
            {
                Location = new Point(rightColX, spinnerTop),
                Size = new Size(colW, stepH)
            };
            btnMinUp.Click += (sender, args) => { editMin = (editMin + 1) % 60; refreshLabels(); };

            var btnMinDown = new DarkSmallButton("▼", DarkTheme.CardElevatedBg, DarkTheme.ControlHoverBg, DarkTheme.TextPrimary, DarkTheme.BorderSubtle)
            {
                Location = new Point(rightColX, spinnerTop + stepH + valH),
                Size = new Size(colW, stepH)
            };
            btnMinDown.Click += (sender, args) => { editMin = (editMin + 59) % 60; refreshLabels(); };

            // 在容器层统一响应滚轮：左半区调小时，右半区调分钟
            MouseEventHandler wheelHandler = (sender, args) =>
            {
                Point localPos = panel.PointToClient(Cursor.Position);
                if (localPos.X < panelW / 2)
                {
                    editHour = args.Delta > 0 ? (editHour + 1) % 24 : (editHour + 23) % 24;
                }
                else
                {
                    editMin = args.Delta > 0 ? (editMin + 1) % 60 : (editMin + 59) % 60;
                }
                refreshLabels();
            };
            panel.MouseWheel += wheelHandler;
            lblHour.MouseWheel += wheelHandler;
            lblMin.MouseWheel += wheelHandler;

            // 快捷分钟按钮：:00 :15 :30 :45
            int quickGap = DarkTheme.Scale(6, s);
            int quickW = (panelW - DarkTheme.Scale(24, s) - quickGap * 3) / 4;
            int[] quickMins = new int[] { 0, 15, 30, 45 };

            for (int i = 0; i < quickMins.Length; i++)
            {
                int qm = quickMins[i];
                var qBtn = new DarkSmallButton(
                    ":" + qm.ToString("00"),
                    DarkTheme.CardBg,
                    DarkTheme.ControlHoverBg,
                    DarkTheme.TextSecondary,
                    DarkTheme.BorderSubtle)
                {
                    Location = new Point(DarkTheme.Scale(12, s) + i * (quickW + quickGap), quickY),
                    Size = new Size(quickW, quickH)
                };
                qBtn.Click += (sender, args) => { editMin = qm; refreshLabels(); };
                panel.Controls.Add(qBtn);
            }

            // 底部确定按钮
            var btnOk = new DarkSmallButton(
                "确定",
                Color.FromArgb(26, 62, 86),
                Color.FromArgb(34, 82, 114),
                DarkTheme.DualAccent,
                Color.FromArgb(120, DarkTheme.DualAccent))
            {
                Location = new Point(DarkTheme.Scale(12, s), okY),
                Size = new Size(panelW - DarkTheme.Scale(24, s), okH)
            };

            panel.Controls.AddRange(new Control[]
            {
                titleLbl,
                btnHourUp,
                lblHour,
                btnHourDown,
                lblColon,
                btnMinUp,
                lblMin,
                btnMinDown,
                btnOk
            });

            // 面板释放时同步释放自建字体，防止反复打开弹窗造成 GDI 句柄泄漏
            panel.Disposed += (sender, args) =>
            {
                titleFont.Dispose();
                numFont.Dispose();
            };

            var host = new ToolStripControlHost(panel)
            {
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                AutoSize = false,
                Size = panel.Size
            };

            if (_popup != null)
            {
                _popup.Dispose();
            }

            _popup = new ToolStripDropDown
            {
                Padding = new Padding(1),
                BackColor = DarkTheme.BorderSubtle
            };
            _popup.Items.Add(host);

            btnOk.Click += (sender, args) =>
            {
                _popup.Close();
                SetTime(editHour, editMin);
            };

            // 显示在按钮左下方（靠右对齐避免超出窗口右边界）
            _popup.Show(this, new Point(Width - panelW, Height + DarkTheme.Scale(4, s)));
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _popup != null)
            {
                _popup.Dispose();
                _popup = null;
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 窗口内底部浮层轻提示胶囊（Toast / Snackbar），用于展示短暂反馈并自动收起，不挤占主布局。
    /// </summary>
    internal sealed class DarkToastOverlay : Control
    {
        private string _message = string.Empty;
        private Color _accentColor = DarkTheme.DualAccent;
        private Color _fillColor = Color.FromArgb(30, 35, 44);
        private string _glyph = "i";

        public DarkToastOverlay()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            Visible = false;
            Cursor = Cursors.Hand;
        }

        public void Configure(string message, string glyph, Color accentColor, Color fillColor, int maxWidth, float dpiScale)
        {
            _message = message ?? string.Empty;
            _glyph = glyph ?? "i";
            _accentColor = accentColor;
            _fillColor = fillColor;

            int minW = DarkTheme.Scale(140, dpiScale);
            int h = DarkTheme.Scale(30, dpiScale);
            int textW;
            using (Font f = DarkTheme.CreateFont(8.4f, FontStyle.Regular))
            {
                textW = TextRenderer.MeasureText(_message, f, Size.Empty, TextFormatFlags.NoPadding).Width;
            }

            int desiredW = textW + DarkTheme.Scale(46, dpiScale);
            int finalW = Math.Max(minW, Math.Min(maxWidth, desiredW));
            Size = new Size(finalW, h);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : DarkTheme.WindowBg);

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float radius = Height * 0.48f;
            using (GraphicsPath path = DarkTheme.CreateRoundedRectPath(rect, radius))
            using (var bgBrush = new SolidBrush(_fillColor))
            using (var borderPen = new Pen(Color.FromArgb(145, _accentColor), Math.Max(1.1f, s)))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
            }

            int dotD = DarkTheme.Scale(16, s);
            int padX = DarkTheme.Scale(12, s);
            int dotY = (Height - dotD) / 2;
            var dotRect = new RectangleF(padX, dotY, dotD, dotD);

            using (var dotBrush = new SolidBrush(Color.FromArgb(42, _accentColor)))
            using (var dotPen = new Pen(Color.FromArgb(140, _accentColor), Math.Max(1f, s * 0.85f)))
            using (Font glyphFont = DarkTheme.CreateFont(7.8f, FontStyle.Bold))
            using (Font msgFont = DarkTheme.CreateFont(8.5f, FontStyle.Regular))
            {
                g.FillEllipse(dotBrush, dotRect);
                g.DrawEllipse(dotPen, dotRect);

                TextRenderer.DrawText(
                    g,
                    _glyph,
                    glyphFont,
                    Rectangle.Round(dotRect),
                    _accentColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                int textX = padX + dotD + DarkTheme.Scale(8, s);
                int textW = Math.Max(20, Width - textX - DarkTheme.Scale(12, s));
                TextRenderer.DrawText(
                    g,
                    _message,
                    msgFont,
                    new Rectangle(textX, 0, textW, Height),
                    DarkTheme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }
    }

    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColorTable())
        {
            RoundedEdges = true;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (var bg = new SolidBrush(Color.FromArgb(34, 37, 44)))
            {
                e.Graphics.FillRectangle(bg, e.AffectedBounds);
            }
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            float s = e.Graphics.DpiX / 96f;
            using (var pen = new Pen(DarkTheme.BorderSubtle, Math.Max(1f, s)))
            {
                Rectangle r = e.AffectedBounds;
                e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            }
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // 不绘制默认浅色图标栏背景，由菜单统一深色背景承接
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !e.Item.Selected)
            {
                return;
            }

            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float padX = DarkTheme.ScaleF(6f, s);
            float padY = DarkTheme.ScaleF(2f, s);
            var rect = new RectangleF(padX, padY, e.Item.Width - padX * 2f, e.Item.Height - padY * 2f);
            using (GraphicsPath path = DarkTheme.CreateRoundedRectPath(rect, DarkTheme.ScaleF(6f, s)))
            using (var brush = new SolidBrush(Color.FromArgb(56, 62, 74)))
            {
                g.FillPath(brush, path);
            }
        }

        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
        {
            if (e.Image == null) return;

            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            int imgSize = DarkTheme.Scale(18, s);
            int x = DarkTheme.Scale(14, s);
            int y = (e.Item.Height - imgSize) / 2;
            var dest = new Rectangle(x, y, imgSize, imgSize);

            if (e.Item.Enabled)
            {
                g.DrawImage(e.Image, dest);
            }
            else
            {
                using (var attrs = new System.Drawing.Imaging.ImageAttributes())
                {
                    var matrix = new System.Drawing.Imaging.ColorMatrix
                    {
                        Matrix00 = 0.45f,
                        Matrix11 = 0.45f,
                        Matrix22 = 0.45f,
                        Matrix33 = 0.42f,
                        Matrix44 = 1.0f
                    };
                    attrs.SetColorMatrix(matrix);
                    g.DrawImage(
                        e.Image,
                        dest,
                        0, 0, e.Image.Width, e.Image.Height,
                        GraphicsUnit.Pixel,
                        attrs);
                }
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool isHeader = e.Item.Tag is string && string.Equals((string)e.Item.Tag, "header", StringComparison.Ordinal);
            bool isLeftAlignedOption = e.Item.Tag is string && string.Equals((string)e.Item.Tag, "leftOption", StringComparison.Ordinal);
            Color textColor = isHeader
                ? DarkTheme.TextSecondary
                : (e.Item.Enabled ? DarkTheme.TextPrimary : DarkTheme.TextDisabled);

            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            int leftX = (isHeader || isLeftAlignedOption) ? DarkTheme.Scale(14, s) : DarkTheme.Scale(42, s);
            int rightPad = DarkTheme.Scale(14, s);
            var textRect = new Rectangle(leftX, 0, Math.Max(20, e.Item.Width - leftX - rightPad), e.Item.Height);

            TextRenderer.DrawText(
                g,
                e.Text,
                e.TextFont,
                textRect,
                textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            float s = e.Graphics.DpiX / 96f;
            int y = e.Item.Height / 2;
            int padX = DarkTheme.Scale(12, s);
            using (var pen = new Pen(DarkTheme.Divider, Math.Max(1f, s * 0.9f)))
            {
                e.Graphics.DrawLine(pen, padX, y, e.Item.Width - padX, y);
            }
        }
    }

    internal sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        public override Color MenuBorder { get { return DarkTheme.BorderSubtle; } }
        public override Color MenuItemBorder { get { return Color.Transparent; } }
        public override Color MenuItemSelected { get { return Color.FromArgb(56, 62, 74); } }
        public override Color ToolStripDropDownBackground { get { return Color.FromArgb(34, 37, 44); } }
        public override Color ImageMarginGradientBegin { get { return Color.FromArgb(34, 37, 44); } }
        public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(34, 37, 44); } }
        public override Color ImageMarginGradientEnd { get { return Color.FromArgb(34, 37, 44); } }
        public override Color SeparatorDark { get { return DarkTheme.Divider; } }
        public override Color SeparatorLight { get { return DarkTheme.Divider; } }
    }
}
