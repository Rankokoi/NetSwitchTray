using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NetSwitchTray.Models;
using NetSwitchTray.Services;
using NetSwitchTray.UI;

namespace NetSwitchTray
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = @"Global\NetSwitchTray_TelecomMobile_SingleInstance";
        private const string ShowWindowEventName = @"Global\NetSwitchTray_TelecomMobile_ShowWindow";

        /// <summary>
        /// 统一从程序集元数据读取版本号（例如 v1.10），避免多处硬编码失步。
        /// </summary>
        internal static string AppVersionTag
        {
            get
            {
                Version v = Assembly.GetExecutingAssembly().GetName().Version;
                if (v == null) return "v1.0";
                return string.Format("v{0}.{1}", v.Major, v.Minor);
            }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            bool startInTray = args != null && args.Any(a =>
                string.Equals(a, StartupManager.TrayArgument, StringComparison.OrdinalIgnoreCase));

            if (!IsRunningAsAdministrator())
            {
                if (!startInTray && TrySignalExistingInstance())
                {
                    return;
                }

                RelaunchElevated(args ?? new string[0]);
                return;
            }

            bool createdNew;
            using (var mutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    if (!startInTray)
                    {
                        TrySignalExistingInstance();
                    }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var logger = new RollingFileLogger();
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) =>
                {
                    logger.Error("UI 线程未处理异常：" + e.Exception.ToString());
                };
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    logger.Error("后台域未处理异常：" + (e.ExceptionObject != null ? e.ExceptionObject.ToString() : "Unknown"));
                };

                AppSettings settings = SettingsStore.Load();
                logger.Info(string.Format(
                    "程序启动 {0}（startInTray={1}, 线路1={2}, 线路2={3}, 每日定时={4}, 设定时间={5:00}:{6:00}）。",
                    AppVersionTag,
                    startInTray,
                    settings.Slot1AdapterName,
                    settings.Slot2AdapterName,
                    settings.DailySwitchToMobileEnabled ? "开启" : "关闭",
                    settings.DailySwitchHour,
                    settings.DailySwitchMinute));

                var backend = new WindowsNetworkBackend(settings.Slot1AdapterName, settings.Slot2AdapterName);
                var coordinator = new SwitchCoordinator(backend, null, settings.Slot1AdapterName, settings.Slot2AdapterName);
                var scheduleService = new DailyScheduleService(
                    settings.DailySwitchToMobileEnabled,
                    null,
                    settings.DailySwitchHour,
                    settings.DailySwitchMinute);

                using (var showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName))
                using (var stopListenerCts = new CancellationTokenSource())
                {
                    var mainForm = new MainForm(coordinator, scheduleService, settings, logger, startInTray);

                    Task.Run(() =>
                    {
                        WaitHandle[] handles = new WaitHandle[] { showWindowEvent, stopListenerCts.Token.WaitHandle };
                        while (!stopListenerCts.IsCancellationRequested)
                        {
                            int idx = WaitHandle.WaitAny(handles);
                            if (idx == 0 && !mainForm.IsDisposed && mainForm.IsHandleCreated)
                            {
                                try
                                {
                                    mainForm.BeginInvoke(new Action(mainForm.ShowFromTray));
                                }
                                catch
                                {
                                    // 忽略退出竞态
                                }
                            }
                            else
                            {
                                break;
                            }
                        }
                    });

                    try
                    {
                        Application.Run(mainForm);
                    }
                    finally
                    {
                        stopListenerCts.Cancel();
                        logger.Info("程序已退出。");
                    }
                }
            }
        }

        private static bool IsRunningAsAdministrator()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    var principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        private static void RelaunchElevated(string[] args)
        {
            try
            {
                string exePath = Application.ExecutablePath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    return;
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = string.Join(" ", args.Select(QuoteArg)),
                    UseShellExecute = true,
                    Verb = "runas"
                };

                Process.Start(startInfo);
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)
                {
                    return;
                }
            }
            catch
            {
            }
        }

        private static bool TrySignalExistingInstance()
        {
            try
            {
                using (EventWaitHandle existingEvent = EventWaitHandle.OpenExisting(ShowWindowEventName))
                {
                    existingEvent.Set();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static string QuoteArg(string arg)
        {
            return arg.Contains(" ") ? "\"" + arg + "\"" : arg;
        }
    }
}
