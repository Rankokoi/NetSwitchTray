using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace NetSwitchTray.UI
{
    internal static class DarkTheme
    {
        public static readonly Color WindowBg = Color.FromArgb(25, 27, 32);
        public static readonly Color CardBg = Color.FromArgb(35, 38, 46);
        public static readonly Color CardElevatedBg = Color.FromArgb(43, 47, 57);
        public static readonly Color ControlHoverBg = Color.FromArgb(52, 57, 69);
        public static readonly Color ControlPressedBg = Color.FromArgb(38, 42, 51);
        public static readonly Color ControlDisabledBg = Color.FromArgb(30, 32, 38);

        public static readonly Color BorderSubtle = Color.FromArgb(56, 61, 74);
        public static readonly Color BorderDisabled = Color.FromArgb(42, 45, 53);
        public static readonly Color Divider = Color.FromArgb(49, 53, 64);

        public static readonly Color TextPrimary = Color.FromArgb(243, 245, 249);
        public static readonly Color TextSecondary = Color.FromArgb(160, 168, 184);
        public static readonly Color TextMuted = Color.FromArgb(115, 123, 138);
        public static readonly Color TextDisabled = Color.FromArgb(95, 101, 114);

        public static readonly Color TelecomAccent = Color.FromArgb(24, 134, 255);
        public static readonly Color MobileAccent = Color.FromArgb(0, 196, 122);
        public static readonly Color DualAccent = Color.FromArgb(96, 205, 255);

        public static readonly Color Success = Color.FromArgb(34, 197, 94);
        public static readonly Color Warning = Color.FromArgb(245, 158, 11);
        public static readonly Color Danger = Color.FromArgb(239, 68, 68);

        public static readonly Color BannerInfoBg = Color.FromArgb(31, 41, 55);
        public static readonly Color BannerWarningBg = Color.FromArgb(58, 42, 22);
        public static readonly Color BannerErrorBg = Color.FromArgb(58, 28, 32);
        public static readonly Color BannerSuccessBg = Color.FromArgb(24, 48, 38);

        public static Font CreateFont(float size, FontStyle style = FontStyle.Regular)
        {
            return new Font("Microsoft YaHei UI", size, style, GraphicsUnit.Point);
        }

        public static int Scale(int logicalPx, float dpiScale)
        {
            return (int)Math.Round(logicalPx * dpiScale);
        }

        public static float ScaleF(float logicalPx, float dpiScale)
        {
            return logicalPx * dpiScale;
        }

        public static Color Blend(Color baseColor, Color targetColor, float amount)
        {
            float t = Math.Max(0f, Math.Min(1f, amount));
            int r = (int)Math.Round(baseColor.R + (targetColor.R - baseColor.R) * t);
            int g = (int)Math.Round(baseColor.G + (targetColor.G - baseColor.G) * t);
            int b = (int)Math.Round(baseColor.B + (targetColor.B - baseColor.B) * t);
            return Color.FromArgb(255, r, g, b);
        }

        public static GraphicsPath CreateRoundedRectPath(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
            if (d <= 0.5f)
            {
                path.AddRectangle(bounds);
                return path;
            }

            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
