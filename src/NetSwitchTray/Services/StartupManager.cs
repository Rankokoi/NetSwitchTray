using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NetSwitchTray.Services
{
    /// <summary>
    /// 管理 Windows 免 UAC 开机自启（基于 Windows 计划任务 HighestAvailable 权限）。
    /// 登录 Windows 后直接以管理员权限静默启动并收进托盘，无需每次手动点击 UAC 弹窗。
    /// 开启/关闭时会自动清理旧版 HKCU\...\Run 注册表项，防止重复启动。
    /// </summary>
    public static class StartupManager
    {
        private const string TaskName = "NetSwitchTray_AutoStart";
        private const string LegacyRunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string LegacyValueName = "NetSwitchTray";
        public const string TrayArgument = "--tray";

        public static bool IsAutoStartEnabled()
        {
            if (IsScheduledTaskInstalled())
            {
                return true;
            }

            return IsLegacyRunEntryPresent();
        }

        public static bool IsScheduledTaskInstalled()
        {
            try
            {
                string output;
                int code = RunSchtasks("/Query /TN \"" + TaskName + "\"", out output);
                return code == 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool SetAutoStartEnabled(bool enabled, out string errorMessage)
        {
            errorMessage = null;
            try
            {
                // 无论开启还是关闭，先清理旧版 HKCU\...\Run 启动项，避免双启动或残留
                DeleteLegacyRunEntry();

                if (!enabled)
                {
                    string delOut;
                    RunSchtasks("/Delete /TN \"" + TaskName + "\" /F", out delOut);
                    return true;
                }

                string exePath = Application.ExecutablePath;
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                {
                    errorMessage = "无法定位当前程序路径。";
                    return false;
                }

                string userId = GetCurrentUserId();
                string workDir = Path.GetDirectoryName(exePath) ?? string.Empty;
                string xmlContent = BuildTaskXml(userId, exePath, TrayArgument, workDir);

                string tempXml = Path.Combine(Path.GetTempPath(), "NetSwitchTray_Task_" + Guid.NewGuid().ToString("N") + ".xml");
                try
                {
                    // Windows 计划任务 XML 标准编码为 UTF-16 LE
                    File.WriteAllText(tempXml, xmlContent, Encoding.Unicode);

                    string createOut;
                    int exitCode = RunSchtasks(
                        string.Format("/Create /TN \"{0}\" /XML \"{1}\" /F", TaskName, tempXml),
                        out createOut);

                    if (exitCode != 0)
                    {
                        errorMessage = string.Format("创建计划任务失败（退出码 {0}）：{1}", exitCode, createOut);
                        return false;
                    }

                    return true;
                }
                finally
                {
                    try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
                }
            }
            catch (Exception ex)
            {
                errorMessage = "设置免 UAC 开机自启失败：" + ex.Message;
                return false;
            }
        }

        private static string GetCurrentUserId()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id != null && !string.IsNullOrWhiteSpace(id.Name))
                    {
                        return id.Name;
                    }
                }
            }
            catch
            {
            }

            return Environment.UserDomainName + "\\" + Environment.UserName;
        }

        private static string BuildTaskXml(string userId, string exePath, string arguments, string workDir)
        {
            string u = SecurityElement.Escape(userId);
            string cmd = SecurityElement.Escape(exePath);
            string args = SecurityElement.Escape(arguments);
            string dir = SecurityElement.Escape(workDir);

            return
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo>\r\n" +
                "    <Description>双线网卡切换（免 UAC 管理员权限登录自启并收进托盘）</Description>\r\n" +
                "  </RegistrationInfo>\r\n" +
                "  <Triggers>\r\n" +
                "    <LogonTrigger>\r\n" +
                "      <Enabled>true</Enabled>\r\n" +
                "      <UserId>" + u + "</UserId>\r\n" +
                "    </LogonTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">\r\n" +
                "      <UserId>" + u + "</UserId>\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>false</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <IdleSettings>\r\n" +
                "      <StopOnIdleEnd>false</StopOnIdleEnd>\r\n" +
                "      <RestartOnIdle>false</RestartOnIdle>\r\n" +
                "    </IdleSettings>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>false</Hidden>\r\n" +
                "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                "    <WakeToRun>false</WakeToRun>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec>\r\n" +
                "      <Command>" + cmd + "</Command>\r\n" +
                "      <Arguments>" + args + "</Arguments>\r\n" +
                "      <WorkingDirectory>" + dir + "</WorkingDirectory>\r\n" +
                "    </Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>\r\n";
        }

        private static int RunSchtasks(string arguments, out string combinedOutput)
        {
            combinedOutput = string.Empty;
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (Process proc = Process.Start(psi))
            {
                if (proc == null) return -1;
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(10000))
                {
                    try { proc.Kill(); } catch { }
                    combinedOutput = "执行 schtasks 超时";
                    return -1;
                }
                combinedOutput = (stderr + " " + stdout).Trim();
                return proc.ExitCode;
            }
        }

        private static bool IsLegacyRunEntryPresent()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, false))
                {
                    string val = key != null ? key.GetValue(LegacyValueName) as string : null;
                    return !string.IsNullOrWhiteSpace(val);
                }
            }
            catch
            {
                return false;
            }
        }

        private static void DeleteLegacyRunEntry()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, true))
                {
                    if (key != null)
                    {
                        key.DeleteValue(LegacyValueName, false);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
