using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace NetSwitchTray.UI
{
    internal static class NativeMethods
    {
        internal const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        internal const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        internal const int DWMWA_BORDER_COLOR = 34;
        internal const int DWMWA_CAPTION_COLOR = 35;

        internal const int DWMWCP_ROUND = 2;

        internal const int WM_SYSCOMMAND = 0x0112;
        internal const int SC_MINIMIZE = 0xF020;
        internal const int WM_NCLBUTTONDOWN = 0x00A1;
        internal const int HTCAPTION = 0x0002;
        internal const int SM_CXSMICON = 49;

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        internal static void BeginWindowDrag(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                ReleaseCapture();
                SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            }
            catch
            {
                // 静默忽略
            }
        }

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        internal static int GetTrayIconPixelSize()
        {
            try
            {
                uint dpi = GetDpiForSystem();
                if (dpi < 96) dpi = 96;
                int px = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
                if (px >= 16 && px <= 64)
                {
                    return px;
                }
            }
            catch
            {
                // 降级到系统默认小图标尺寸
            }

            int fallback = System.Windows.Forms.SystemInformation.SmallIconSize.Width;
            if (fallback < 16) return 16;
            if (fallback > 64) return 64;
            return fallback;
        }

        internal static void ApplyWindows11DarkWindowChrome(IntPtr hwnd, Color captionColor, Color borderColor)
        {
            if (hwnd == IntPtr.Zero) return;

            try
            {
                int useDark = 1;
                int hr = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
                if (hr != 0)
                {
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useDark, sizeof(int));
                }

                int cornerPref = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

                int captionColorRef = ToColorRef(captionColor);
                DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColorRef, sizeof(int));

                int borderColorRef = ToColorRef(borderColor);
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColorRef, sizeof(int));
            }
            catch
            {
                // 静默降级
            }
        }

        private static int ToColorRef(Color color)
        {
            return color.R | (color.G << 8) | (color.B << 16);
        }
    }
}
