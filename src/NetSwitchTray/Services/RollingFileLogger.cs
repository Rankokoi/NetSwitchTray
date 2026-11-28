using System;
using System.IO;
using System.Text;

namespace NetSwitchTray.Services
{
    /// <summary>
    /// 线程安全的本地滚动文件日志（存放在 %LocalAppData%\NetSwitchTray\logs\app.log）。
    /// 单文件达到上限（默认 512 KB）时自动滚动保留 app.log.1 / app.log.2，防止无限膨胀。
    /// </summary>
    public sealed class RollingFileLogger
    {
        private const long DefaultMaxFileBytes = 512 * 1024;
        private const int DefaultMaxBackups = 2;

        private readonly object _sync = new object();
        private readonly string _logDir;
        private readonly string _logFilePath;
        private readonly long _maxFileBytes;
        private readonly int _maxBackups;

        public string LogDirectory { get { return _logDir; } }
        public string LogFilePath { get { return _logFilePath; } }

        public RollingFileLogger(long maxFileBytes = DefaultMaxFileBytes, int maxBackups = DefaultMaxBackups)
        {
            _maxFileBytes = maxFileBytes;
            _maxBackups = maxBackups;
            _logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NetSwitchTray",
                "logs");
            _logFilePath = Path.Combine(_logDir, "app.log");
        }

        public void Info(string message)
        {
            Write("INFO", message);
        }

        public void Warn(string message)
        {
            Write("WARN", message);
        }

        public void Error(string message)
        {
            Write("ERROR", message);
        }

        public void Write(string level, string message)
        {
            if (string.IsNullOrEmpty(message)) return;

            string line = string.Format(
                "[{0}] [{1}] {2}{3}",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                level,
                message.Replace("\r", " ").Replace("\n", " "),
                Environment.NewLine);

            lock (_sync)
            {
                try
                {
                    if (!Directory.Exists(_logDir))
                    {
                        Directory.CreateDirectory(_logDir);
                    }

                    RotateIfNeeded();

                    bool fileExists = File.Exists(_logFilePath);
                    using (var fs = new FileStream(_logFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    {
                        if (!fileExists || fs.Length == 0)
                        {
                            byte[] bom = Encoding.UTF8.GetPreamble();
                            fs.Write(bom, 0, bom.Length);
                        }

                        byte[] data = Encoding.UTF8.GetBytes(line);
                        fs.Write(data, 0, data.Length);
                        fs.Flush();
                    }
                }
                catch
                {
                    // 日志写入失败不影响主功能运行
                }
            }
        }

        public string ReadRecentLogs(int maxBytes = 128 * 1024)
        {
            lock (_sync)
            {
                try
                {
                    if (!File.Exists(_logFilePath))
                    {
                        return "暂无日志记录。";
                    }

                    using (var fs = new FileStream(_logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        if (fs.Length == 0)
                        {
                            return "暂无日志记录。";
                        }

                        long startOffset = fs.Length > maxBytes ? fs.Length - maxBytes : 0;
                        fs.Seek(startOffset, SeekOrigin.Begin);

                        int toRead = (int)(fs.Length - startOffset);
                        byte[] buf = new byte[toRead];
                        int read = fs.Read(buf, 0, toRead);
                        string text = Encoding.UTF8.GetString(buf, 0, read);

                        // 去掉开头可能的 BOM 或截断残行
                        if (text.Length > 0 && text[0] == '\uFEFF')
                        {
                            text = text.Substring(1);
                        }

                        if (startOffset > 0)
                        {
                            int firstNewLine = text.IndexOf('\n');
                            if (firstNewLine >= 0 && firstNewLine + 1 < text.Length)
                            {
                                text = "（已截断更早日志，仅展示最近记录）" + Environment.NewLine + text.Substring(firstNewLine + 1);
                            }
                        }

                        return text;
                    }
                }
                catch (Exception ex)
                {
                    return "读取日志失败：" + ex.Message;
                }
            }
        }

        public void ClearLogs()
        {
            lock (_sync)
            {
                try
                {
                    if (File.Exists(_logFilePath))
                    {
                        File.WriteAllText(_logFilePath, string.Empty, Encoding.UTF8);
                    }

                    for (int i = 1; i <= _maxBackups; i++)
                    {
                        string backup = _logFilePath + "." + i;
                        if (File.Exists(backup))
                        {
                            File.Delete(backup);
                        }
                    }
                }
                catch
                {
                    // 忽略
                }
            }
        }

        private void RotateIfNeeded()
        {
            if (!File.Exists(_logFilePath)) return;

            var info = new FileInfo(_logFilePath);
            if (info.Length < _maxFileBytes) return;

            for (int i = _maxBackups; i >= 1; i--)
            {
                string src = i == 1 ? _logFilePath : _logFilePath + "." + (i - 1);
                string dst = _logFilePath + "." + i;

                if (File.Exists(dst))
                {
                    File.Delete(dst);
                }
                if (File.Exists(src))
                {
                    File.Move(src, dst);
                }
            }
        }
    }
}
