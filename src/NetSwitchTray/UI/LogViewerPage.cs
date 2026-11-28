using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using NetSwitchTray.Services;

namespace NetSwitchTray.UI
{
    /// <summary>
    /// 嵌入主窗口的「运行日志」页面（零二级弹窗，切到此页按需加载最新日志）。
    /// </summary>
    internal sealed class LogViewerPage : Panel
    {
        private readonly RollingFileLogger _logger;
        private readonly float _dpiScale;
        private readonly TextBox _logBox;

        public event Action<string, string, Color, Color> ToastRequested;

        public LogViewerPage(RollingFileLogger logger, float dpiScale, Size pageSize)
        {
            _logger = logger;
            _dpiScale = dpiScale;

            Size = pageSize;
            BackColor = DarkTheme.WindowBg;
            DoubleBuffered = true;

            int topH = S(26);
            var titleLabel = new Label
            {
                Text = "本地滚动日志（app.log）",
                Location = new Point(0, 0),
                Size = new Size(S(210), topH),
                Font = DarkTheme.CreateFont(8.4f, FontStyle.Bold),
                ForeColor = DarkTheme.TextSecondary,
                BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleLeft
            };

            var clearBtn = new DarkSmallButton("清空", DarkTheme.CardBg, DarkTheme.ControlHoverBg, DarkTheme.TextSecondary, DarkTheme.BorderSubtle)
            {
                Location = new Point(Width - S(48), 0),
                Size = new Size(S(48), topH),
                HoverFgColor = Color.White
            };
            clearBtn.Click += (s, e) =>
            {
                _logger.ClearLogs();
                ReloadLogs();
                RaiseToast("已清空本地日志", "✓", DarkTheme.DualAccent, DarkTheme.BannerInfoBg);
            };

            var openDirBtn = new DarkSmallButton("打开目录", DarkTheme.CardBg, DarkTheme.ControlHoverBg, DarkTheme.TextSecondary, DarkTheme.BorderSubtle)
            {
                Location = new Point(clearBtn.Left - S(6) - S(68), 0),
                Size = new Size(S(68), topH),
                HoverFgColor = Color.White
            };
            openDirBtn.Click += (s, e) =>
            {
                try
                {
                    Process.Start("explorer.exe", _logger.LogDirectory);
                }
                catch { }
            };

            var refreshBtn = new DarkSmallButton("刷新", DarkTheme.CardBg, DarkTheme.ControlHoverBg, DarkTheme.TextSecondary, DarkTheme.BorderSubtle)
            {
                Location = new Point(openDirBtn.Left - S(6) - S(48), 0),
                Size = new Size(S(48), topH),
                HoverFgColor = Color.White
            };
            refreshBtn.Click += (s, e) => ReloadLogs();

            int boxTop = topH + S(8);
            var card = new DarkCardPanel
            {
                Location = new Point(0, boxTop),
                Size = new Size(Width, Height - boxTop),
                CornerRadius = 10f,
                FillColor = Color.FromArgb(20, 22, 27),
                BorderColor = DarkTheme.BorderSubtle
            };

            int pad = S(8);
            _logBox = new TextBox
            {
                Location = new Point(pad, pad),
                Size = new Size(card.Width - pad * 2, card.Height - pad * 2),
                Multiline = true,
                ReadOnly = true,
                WordWrap = false,
                ScrollBars = ScrollBars.Both,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(20, 22, 27),
                ForeColor = Color.FromArgb(200, 210, 226),
                Font = new Font("Consolas", 8.5f, FontStyle.Regular, GraphicsUnit.Point)
            };
            card.Controls.Add(_logBox);

            Controls.AddRange(new Control[] { titleLabel, refreshBtn, openDirBtn, clearBtn, card });
        }

        private int S(int px) { return DarkTheme.Scale(px, _dpiScale); }

        public void ActivatePage()
        {
            ReloadLogs();
        }

        public void ReloadLogs()
        {
            string text = _logger.ReadRecentLogs(64 * 1024);
            _logBox.Text = string.IsNullOrWhiteSpace(text) ? "（暂无运行日志）" : text;
            _logBox.SelectionStart = _logBox.Text.Length;
            _logBox.ScrollToCaret();
        }

        private void RaiseToast(string msg, string glyph, Color accent, Color fill)
        {
            Action<string, string, Color, Color> h = ToastRequested;
            if (h != null) h(msg, glyph, accent, fill);
        }
    }
}
