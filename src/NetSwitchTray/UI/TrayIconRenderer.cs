using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using NetSwitchTray.Models;

namespace NetSwitchTray.UI
{
    public enum OperatorLogoKind
    {
        Telecom,
        Mobile,
        Dual,
        Offline
    }

    public sealed class ManagedIconHandle : IDisposable
    {
        private IntPtr _hIcon;
        private bool _disposed;

        public Icon Icon { get; private set; }

        public ManagedIconHandle(Bitmap bitmap)
        {
            Icon created = TryCreate32BitAlphaIcon(bitmap);
            if (created != null)
            {
                Icon = created;
                _hIcon = IntPtr.Zero;
            }
            else
            {
                _hIcon = bitmap.GetHicon();
                Icon = Icon.FromHandle(_hIcon);
            }
        }

        private static Icon TryCreate32BitAlphaIcon(Bitmap bmp)
        {
            try
            {
                int w = bmp.Width;
                int h = bmp.Height;
                if (w <= 0 || h <= 0 || w > 256 || h > 256) return null;

                int xorRowBytes = w * 4;
                int andRowBytes = ((w + 31) / 32) * 4;
                int xorSize = xorRowBytes * h;
                int andSize = andRowBytes * h;
                int dibSize = 40 + xorSize + andSize;

                byte[] pixels = new byte[xorSize];
                BitmapData data = bmp.LockBits(
                    new Rectangle(0, 0, w, h),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < h; y++)
                    {
                        IntPtr srcRow = new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride);
                        Marshal.Copy(srcRow, pixels, y * xorRowBytes, xorRowBytes);
                    }
                }
                finally
                {
                    bmp.UnlockBits(data);
                }

                using (var ms = new MemoryStream(22 + dibSize))
                using (var bw = new BinaryWriter(ms))
                {
                    // ICONDIR
                    bw.Write((ushort)0);
                    bw.Write((ushort)1);
                    bw.Write((ushort)1);

                    // ICONDIRENTRY
                    bw.Write((byte)(w >= 256 ? 0 : w));
                    bw.Write((byte)(h >= 256 ? 0 : h));
                    bw.Write((byte)0);
                    bw.Write((byte)0);
                    bw.Write((ushort)1);
                    bw.Write((ushort)32);
                    bw.Write((uint)dibSize);
                    bw.Write((uint)22);

                    // BITMAPINFOHEADER
                    bw.Write((uint)40);
                    bw.Write(w);
                    bw.Write(h * 2);
                    bw.Write((ushort)1);
                    bw.Write((ushort)32);
                    bw.Write((uint)0);
                    bw.Write((uint)(xorSize + andSize));
                    bw.Write(0);
                    bw.Write(0);
                    bw.Write((uint)0);
                    bw.Write((uint)0);

                    // XOR 32bpp BGRA (bottom-up)
                    for (int y = h - 1; y >= 0; y--)
                    {
                        bw.Write(pixels, y * xorRowBytes, xorRowBytes);
                    }

                    // AND 1bpp mask (bottom-up): 仅全透明像素置 1，保留全部半透明抗锯齿边缘
                    byte[] andRow = new byte[andRowBytes];
                    for (int y = h - 1; y >= 0; y--)
                    {
                        Array.Clear(andRow, 0, andRowBytes);
                        int rowBase = y * xorRowBytes;
                        for (int x = 0; x < w; x++)
                        {
                            if (pixels[rowBase + x * 4 + 3] == 0)
                            {
                                andRow[x >> 3] |= (byte)(0x80 >> (x & 7));
                            }
                        }
                        bw.Write(andRow, 0, andRowBytes);
                    }

                    bw.Flush();
                    ms.Position = 0;
                    return new Icon(ms);
                }
            }
            catch
            {
                return null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Icon.Dispose();
            if (_hIcon != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(_hIcon);
                _hIcon = IntPtr.Zero;
            }
        }
    }

    /// <summary>
    /// 矢量渲染高对比蓝/绿运营商 Logo 与托盘状态图标（方案 3：极简单主标 + 双线副色圆点）：
    /// - 电信：亮钴蓝主调；移动：鲜明翠绿主调，16px 任务栏下 0.1 秒一眼分辨。
    /// - 单线路：满画幅显示对应运营商 Logo。
    /// - 双启用：满画幅显示当前默认出口运营商 Logo，右下角带透明镂空描边的副线路亮色圆点。
    /// - 后台切换中：围绕 Logo 绘制平滑旋转进度弧；暂停保护中：右上角显示警示徽标。
    /// </summary>
    public static class TrayIconRenderer
    {
        public static OperatorLogoKind ResolveOperatorLogo(string adapterName, OperatorLogoKind fallback)
        {
            if (string.IsNullOrWhiteSpace(adapterName)) return fallback;
            string lower = adapterName.ToLowerInvariant();
            if (adapterName.Contains("电信") || lower.Contains("telecom") || lower.Contains("chinanet"))
            {
                return OperatorLogoKind.Telecom;
            }
            if (adapterName.Contains("移动") || lower.Contains("mobile") || lower.Contains("cmcc"))
            {
                return OperatorLogoKind.Mobile;
            }
            return fallback;
        }

        public static Color ResolveAccentColor(OperatorLogoKind kind)
        {
            switch (kind)
            {
                case OperatorLogoKind.Telecom: return Color.FromArgb(41, 152, 255);
                case OperatorLogoKind.Mobile: return Color.FromArgb(30, 232, 122);
                default: return DarkTheme.DualAccent;
            }
        }

        /// <summary>
        /// activeDefaultSlot: 1 = 当前默认走线路1，2 = 当前默认走线路2，0 = 同跃点/未知。
        /// 使用 4x 超采样高精度缩放到原生像素尺寸，彻底消除 Windows 托盘二次缩放带来的边缘锯齿。
        /// </summary>
        public static ManagedIconHandle CreateTrayIcon(
            NetworkMode mode,
            bool isBusy = false,
            int animationFrame = 0,
            bool isPaused = false,
            int pixelSize = 64,
            OperatorLogoKind slot1Logo = OperatorLogoKind.Telecom,
            OperatorLogoKind slot2Logo = OperatorLogoKind.Mobile,
            int activeDefaultSlot = 0)
        {
            int targetSize = Math.Max(16, Math.Min(256, pixelSize));
            int renderSize = Math.Min(256, targetSize * 4);

            using (Bitmap highRes = RenderTrayBitmap(mode, renderSize, isBusy, animationFrame, isPaused, slot1Logo, slot2Logo, activeDefaultSlot))
            using (Bitmap finalBmp = DownsampleHighQuality(highRes, targetSize))
            {
                return new ManagedIconHandle(finalBmp);
            }
        }

        private static Bitmap DownsampleHighQuality(Bitmap source, int targetSize)
        {
            var dest = new Bitmap(targetSize, targetSize, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dest))
            using (var attrs = new ImageAttributes())
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.Clear(Color.Transparent);

                attrs.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(
                    source,
                    new Rectangle(0, 0, targetSize, targetSize),
                    0, 0, source.Width, source.Height,
                    GraphicsUnit.Pixel,
                    attrs);
            }
            return dest;
        }

        /// <summary>
        /// 生成窗口/按钮/卡片使用的透明底高清矢量位图。
        /// </summary>
        public static Bitmap RenderLogoBitmap(OperatorLogoKind kind, int pixelSize, bool dimmed = false)
        {
            Bitmap bmp = RenderStaticLogoBitmap(kind, pixelSize);
            if (!dimmed)
            {
                return bmp;
            }

            var dimmedBmp = new Bitmap(pixelSize, pixelSize, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dimmedBmp))
            using (var attrs = new ImageAttributes())
            {
                g.Clear(Color.Transparent);
                var matrix = new ColorMatrix
                {
                    Matrix00 = 0.45f,
                    Matrix11 = 0.45f,
                    Matrix22 = 0.45f,
                    Matrix33 = 0.42f,
                    Matrix44 = 1.0f
                };
                attrs.SetColorMatrix(matrix);
                g.DrawImage(
                    bmp,
                    new Rectangle(0, 0, pixelSize, pixelSize),
                    0, 0, pixelSize, pixelSize,
                    GraphicsUnit.Pixel,
                    attrs);
            }

            bmp.Dispose();
            return dimmedBmp;
        }

        private static Bitmap RenderStaticLogoBitmap(OperatorLogoKind kind, int size)
        {
            int targetSize = Math.Max(8, size);
            int renderSize = Math.Min(256, targetSize * 4);
            using (var highRes = new Bitmap(renderSize, renderSize, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(highRes))
                {
                    ConfigureHighQuality(g);
                    var logoRect = new RectangleF(renderSize * 0.03f, renderSize * 0.03f, renderSize * 0.94f, renderSize * 0.94f);
                    switch (kind)
                    {
                        case OperatorLogoKind.Telecom:
                            DrawTelecomLogo(g, logoRect, false);
                            break;
                        case OperatorLogoKind.Mobile:
                            DrawMobileLogo(g, logoRect, false);
                            break;
                        case OperatorLogoKind.Dual:
                            DrawDualStackedLogo(g, logoRect, false);
                            break;
                        default:
                            DrawDualStackedLogo(g, logoRect, true);
                            break;
                    }
                }
                return DownsampleHighQuality(highRes, targetSize);
            }
        }

        private static Bitmap RenderTrayBitmap(
            NetworkMode mode,
            int size,
            bool isBusy,
            int animationFrame,
            bool isPaused,
            OperatorLogoKind slot1Logo,
            OperatorLogoKind slot2Logo,
            int activeDefaultSlot)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                ConfigureHighQuality(g);

                RectangleF logoRect = isBusy
                    ? new RectangleF(size * 0.14f, size * 0.14f, size * 0.72f, size * 0.72f)
                    : new RectangleF(0f, 0f, size, size);

                switch (mode)
                {
                    case NetworkMode.TelecomOnly:
                        DrawOperatorLogo(g, slot1Logo, logoRect, false);
                        break;

                    case NetworkMode.MobileOnly:
                        DrawOperatorLogo(g, slot2Logo, logoRect, false);
                        break;

                    case NetworkMode.BothEnabled:
                        if (activeDefaultSlot == 1)
                        {
                            // 方案 3：当前默认线路1 -> 满画幅主标 + 右下线路2副色圆点
                            DrawOperatorLogo(g, slot1Logo, logoRect, false);
                            DrawSecondaryDotBadge(g, logoRect, ResolveAccentColor(slot2Logo));
                        }
                        else if (activeDefaultSlot == 2)
                        {
                            // 方案 3：当前默认线路2 -> 满画幅主标 + 右下线路1副色圆点
                            DrawOperatorLogo(g, slot2Logo, logoRect, false);
                            DrawSecondaryDotBadge(g, logoRect, ResolveAccentColor(slot1Logo));
                        }
                        else
                        {
                            // 同跃点或尚无明确主出口时，展示双 Logo 叠放
                            DrawDualStackedLogo(g, logoRect, false);
                        }
                        break;

                    default:
                        DrawDualStackedLogo(g, logoRect, true);
                        break;
                }

                if (isBusy)
                {
                    DrawProgressRing(g, size, animationFrame);
                }
                else if (isPaused)
                {
                    DrawPausedBadge(g, size);
                }
            }

            return bmp;
        }

        private static void ConfigureHighQuality(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);
        }

        private static void DrawOperatorLogo(Graphics g, OperatorLogoKind kind, RectangleF rect, bool grayscale, bool boldContour = false)
        {
            if (kind == OperatorLogoKind.Mobile)
            {
                DrawMobileLogo(g, rect, grayscale, boldContour);
            }
            else
            {
                DrawTelecomLogo(g, rect, grayscale, boldContour);
            }
        }

        /// <summary>
        /// 方案 3 右下角副线路亮色圆点（带透明镂空分隔边，小尺寸下干净利落）。
        /// </summary>
        private static void DrawSecondaryDotBadge(Graphics g, RectangleF bounds, Color dotColor)
        {
            float r = bounds.Width * 0.165f;
            float cx = bounds.Right - r * 1.05f;
            float cy = bounds.Bottom - r * 1.05f;
            float holeR = r * 1.48f;

            CompositingMode prev = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            using (var clearBrush = new SolidBrush(Color.Transparent))
            {
                g.FillEllipse(clearBrush, cx - holeR, cy - holeR, holeR * 2f, holeR * 2f);
            }
            g.CompositingMode = prev;

            using (var dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBrush, cx - r, cy - r, r * 2f, r * 2f);
            }
        }

        /// <summary>
        /// 透明底双 Logo 叠放（用于「同时启用」按钮、菜单图标及同跃点兜底）。
        /// </summary>
        private static void DrawDualStackedLogo(Graphics g, RectangleF bounds, bool grayscale)
        {
            float w = bounds.Width;
            float h = bounds.Height;

            var telecomRect = new RectangleF(bounds.X, bounds.Y, w * 0.62f, h * 0.62f);
            DrawTelecomLogo(g, telecomRect, grayscale, boldContour: true);

            var mobileRect = new RectangleF(bounds.X + w * 0.36f, bounds.Y + h * 0.36f, w * 0.64f, h * 0.64f);

            CompositingMode prevMode = g.CompositingMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            DrawMobileLogoKnockout(g, mobileRect);
            g.CompositingMode = prevMode;

            DrawMobileLogo(g, mobileRect, grayscale, boldContour: true);
        }

        /// <summary>
        /// 中国电信高对比钴蓝圆角徽章 T（样式 A，与移动翠绿圆角徽章 M 完全配套，满画幅零锯齿）。
        /// </summary>
        private static void DrawTelecomLogo(Graphics g, RectangleF rect, bool grayscale, bool boldContour = false)
        {
            float x = rect.X;
            float y = rect.Y;
            float w = rect.Width;
            float h = rect.Height;

            float pad = Math.Max(0.5f, w * 0.008f);
            var badgeRect = new RectangleF(x + pad, y + pad, w - pad * 2f, h - pad * 2f);
            float radius = badgeRect.Width * 0.25f;

            Color topLight = grayscale ? Color.FromArgb(165, 172, 184) : Color.FromArgb(59, 178, 255);
            Color bottomDeep = grayscale ? Color.FromArgb(124, 131, 142) : Color.FromArgb(0, 98, 255);
            Color letterColor = grayscale ? Color.FromArgb(34, 38, 44) : Color.FromArgb(8, 31, 68);

            using (GraphicsPath badgePath = CreateRoundedRectPath(badgeRect, radius))
            using (var gradBrush = new LinearGradientBrush(badgeRect, topLight, bottomDeep, 45f))
            {
                gradBrush.WrapMode = WrapMode.TileFlipXY;
                g.FillPath(gradBrush, badgePath);
            }

            float stroke = Math.Max(2.0f, w * (boldContour ? 0.175f : 0.16f));
            using (var tPen = new Pen(letterColor, stroke))
            {
                tPen.StartCap = LineCap.Round;
                tPen.EndCap = LineCap.Round;
                tPen.LineJoin = LineJoin.Round;

                float topY = y + h * 0.29f;
                float midX = x + w * 0.50f;
                g.DrawLine(tPen, x + w * 0.24f, topY, x + w * 0.76f, topY);
                g.DrawLine(tPen, midX, topY, midX, y + h * 0.75f);
            }
        }

        /// <summary>
        /// 中国移动高对比翠绿圆角徽章 M（样式 E，透明底满画幅，与微信等标准托盘图标等大）。
        /// </summary>
        private static void DrawMobileLogo(Graphics g, RectangleF rect, bool grayscale, bool boldContour = false)
        {
            float x = rect.X;
            float y = rect.Y;
            float w = rect.Width;
            float h = rect.Height;

            float pad = Math.Max(0.5f, w * 0.008f);
            var badgeRect = new RectangleF(x + pad, y + pad, w - pad * 2f, h - pad * 2f);
            float radius = badgeRect.Width * 0.25f;

            Color topLight = grayscale ? Color.FromArgb(166, 173, 184) : Color.FromArgb(109, 251, 139);
            Color bottomDeep = grayscale ? Color.FromArgb(124, 131, 142) : Color.FromArgb(0, 200, 83);
            Color letterColor = grayscale ? Color.FromArgb(34, 38, 44) : Color.FromArgb(13, 38, 24);

            using (GraphicsPath badgePath = CreateRoundedRectPath(badgeRect, radius))
            using (var gradBrush = new LinearGradientBrush(badgeRect, topLight, bottomDeep, 45f))
            {
                gradBrush.WrapMode = WrapMode.TileFlipXY;
                g.FillPath(gradBrush, badgePath);
            }

            float stroke = Math.Max(1.8f, w * (boldContour ? 0.16f : 0.145f));
            var mPoints = new[]
            {
                new PointF(x + w * 0.25f, y + h * 0.73f),
                new PointF(x + w * 0.25f, y + h * 0.28f),
                new PointF(x + w * 0.50f, y + h * 0.54f),
                new PointF(x + w * 0.75f, y + h * 0.28f),
                new PointF(x + w * 0.75f, y + h * 0.73f)
            };

            using (var mPen = new Pen(letterColor, stroke))
            {
                mPen.StartCap = LineCap.Round;
                mPen.EndCap = LineCap.Round;
                mPen.LineJoin = LineJoin.Round;
                g.DrawLines(mPen, mPoints);
            }
        }

        private static void DrawMobileLogoKnockout(Graphics g, RectangleF rect)
        {
            float pad = Math.Max(1.2f, rect.Width * 0.045f);
            float innerPad = Math.Max(0.5f, rect.Width * 0.008f);
            var expanded = new RectangleF(
                rect.X + innerPad - pad,
                rect.Y + innerPad - pad,
                rect.Width - innerPad * 2f + pad * 2f,
                rect.Height - innerPad * 2f + pad * 2f);

            using (GraphicsPath knockoutPath = CreateRoundedRectPath(expanded, expanded.Width * 0.26f))
            using (var clearBrush = new SolidBrush(Color.Transparent))
            {
                g.FillPath(clearBrush, knockoutPath);
            }
        }

        private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
        {
            float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) * 0.5f);
            float d = r * 2f;
            var path = new GraphicsPath();
            if (r <= 0.1f)
            {
                path.AddRectangle(rect);
                return path;
            }

            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private static void DrawProgressRing(Graphics g, int size, int animationFrame)
        {
            float ringWidth = Math.Max(2.5f, size * 0.085f);
            float margin = ringWidth * 0.65f;
            var ringRect = new RectangleF(margin, margin, size - margin * 2f, size - margin * 2f);

            using (var trackPen = new Pen(Color.FromArgb(95, 148, 163, 184), ringWidth))
            {
                g.DrawEllipse(trackPen, ringRect);
            }

            float startAngle = (animationFrame * 30f) % 360f;
            using (var arcPen = new Pen(Color.FromArgb(255, 96, 205, 255), ringWidth))
            {
                arcPen.StartCap = LineCap.Round;
                arcPen.EndCap = LineCap.Round;
                g.DrawArc(arcPen, ringRect, startAngle, 120f);
            }
        }

        private static void DrawPausedBadge(Graphics g, int size)
        {
            float d = size * 0.34f;
            var badgeRect = new RectangleF(size - d - 1f, 1f, d, d);

            using (var bgBrush = new SolidBrush(DarkTheme.Warning))
            using (var borderPen = new Pen(Color.FromArgb(220, 20, 22, 26), Math.Max(1.4f, size * 0.04f)))
            {
                g.FillEllipse(bgBrush, badgeRect);
                g.DrawEllipse(borderPen, badgeRect);
            }

            float cx = badgeRect.X + badgeRect.Width * 0.5f;
            using (var markPen = new Pen(Color.FromArgb(25, 27, 32), Math.Max(1.6f, d * 0.16f)))
            using (var dotBrush = new SolidBrush(Color.FromArgb(25, 27, 32)))
            {
                markPen.StartCap = LineCap.Round;
                markPen.EndCap = LineCap.Round;
                g.DrawLine(markPen, cx, badgeRect.Y + d * 0.26f, cx, badgeRect.Y + d * 0.56f);
                float dotR = Math.Max(1.0f, d * 0.09f);
                g.FillEllipse(dotBrush, cx - dotR, badgeRect.Y + d * 0.68f, dotR * 2f, dotR * 2f);
            }
        }
    }
}
