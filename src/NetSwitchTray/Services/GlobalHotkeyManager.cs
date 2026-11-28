using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace NetSwitchTray.Services
{
    /// <summary>
    /// 轻量级 Win32 全局热键管理器（支持用户自定义组合键，无底层键盘钩子开销）。
    /// </summary>
    public sealed class GlobalHotkeyManager : IDisposable
    {
        public const int WmHotkey = 0x0312;
        public const uint ModAlt = 0x0001u;
        public const uint ModControl = 0x0002u;
        public const uint ModShift = 0x0004u;
        public const uint ModWin = 0x0008u;
        private const uint ModNoRepeat = 0x4000u;
        private const int HotkeyId = 0x4E53; // "NS"

        public const uint DefaultModifiers = ModControl | ModAlt;
        public const Keys DefaultKey = Keys.S;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private IntPtr _boundHwnd = IntPtr.Zero;
        private bool _isRegistered;
        private uint _modifiers = DefaultModifiers;
        private Keys _key = DefaultKey;
        private bool _disposed;

        public event Action HotkeyPressed;

        public bool IsRegistered
        {
            get { return _isRegistered; }
        }

        public string DisplayShortcut
        {
            get { return FormatShortcut(_modifiers, _key); }
        }

        public static string FormatShortcut(uint modifiers, Keys key)
        {
            var parts = new List<string>();
            if ((modifiers & ModControl) != 0u) parts.Add("Ctrl");
            if ((modifiers & ModAlt) != 0u) parts.Add("Alt");
            if ((modifiers & ModShift) != 0u) parts.Add("Shift");
            if ((modifiers & ModWin) != 0u) parts.Add("Win");
            parts.Add(FormatKeyName(key));
            return string.Join("+", parts.ToArray());
        }

        public static bool IsSupportedKey(Keys key)
        {
            if (key >= Keys.A && key <= Keys.Z) return true;
            if (key >= Keys.D0 && key <= Keys.D9) return true;
            if (key >= Keys.F1 && key <= Keys.F12) return true;
            if (key >= Keys.NumPad0 && key <= Keys.NumPad9) return true;
            if (key == Keys.Space || key == Keys.Tab || key == Keys.Home || key == Keys.End ||
                key == Keys.PageUp || key == Keys.PageDown || key == Keys.Insert || key == Keys.Delete)
            {
                return true;
            }
            return false;
        }

        private static string FormatKeyName(Keys key)
        {
            if (key >= Keys.D0 && key <= Keys.D9)
            {
                return ((int)(key - Keys.D0)).ToString();
            }
            if (key >= Keys.NumPad0 && key <= Keys.NumPad9)
            {
                return "Num" + ((int)(key - Keys.NumPad0)).ToString();
            }
            return key.ToString();
        }

        public bool TryRegister(IntPtr hwnd, uint modifiers, Keys key, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (_disposed || hwnd == IntPtr.Zero)
            {
                errorMessage = "窗口句柄尚未就绪。";
                return false;
            }

            uint cleanMods = modifiers & 0x000Fu;
            if (cleanMods == 0u || !IsSupportedKey(key))
            {
                errorMessage = "热键必须包含至少一个修饰键（Ctrl/Alt/Shift）与有效主键。";
                return false;
            }

            Unregister();

            bool ok = RegisterHotKey(hwnd, HotkeyId, cleanMods | ModNoRepeat, (uint)key);
            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                errorMessage = string.Format("热键 {0} 注册失败（可能已被其他软件占用，错误码 {1}）。", FormatShortcut(cleanMods, key), err);
                return false;
            }

            _boundHwnd = hwnd;
            _modifiers = cleanMods;
            _key = key;
            _isRegistered = true;
            return true;
        }

        public void Unregister()
        {
            if (_isRegistered && _boundHwnd != IntPtr.Zero)
            {
                try
                {
                    UnregisterHotKey(_boundHwnd, HotkeyId);
                }
                catch
                {
                    // 忽略释放阶段异常
                }
            }

            _isRegistered = false;
            _boundHwnd = IntPtr.Zero;
        }

        public bool HandleWindowMessage(ref Message m)
        {
            if (m.Msg == WmHotkey && m.WParam.ToInt32() == HotkeyId)
            {
                Action h = HotkeyPressed;
                if (h != null) h();
                return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Unregister();
        }
    }
}
