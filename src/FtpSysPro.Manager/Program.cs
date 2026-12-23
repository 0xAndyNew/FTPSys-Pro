using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Resources;
using FtpSysPro.Manager.UI;

namespace FtpSysPro.Manager
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = "FtpSysPro.Manager.SingleInstanceMutex";
        private static Mutex _singleInstanceMutex;

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr changeInfo);

        public const uint MSGFLT_ALLOW = 1;
        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xffff);
        public static readonly uint WM_SHOW_FTPSYSPRO = RegisterWindowMessage("FtpSysPro_Manager_ShowMainWindow");

        public static bool IsAdministrator()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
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

        [STAThread]
        private static void Main(string[] args)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            // Register global exception handlers immediately so startup crashes are captured and logged
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                LogCrash("AppDomain.UnhandledException", ex, e.ExceptionObject?.ToString());
                if (!e.IsTerminating)
                {
                    string msg = Strings.IsVi
                        ? "Đã xảy ra lỗi không mong muốn trong FTPSys Pro Manager:\n\n" + (ex?.Message ?? e.ExceptionObject?.ToString())
                        : "An unexpected error occurred in FTPSys Pro Manager:\n\n" + (ex?.Message ?? e.ExceptionObject?.ToString());
                    try { MessageBox.Show(msg, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
                }
            };

            Application.ThreadException += (s, e) =>
            {
                LogCrash("Application.ThreadException", e.Exception, null);
                string msg = (Strings.IsVi ? "Đã xảy ra lỗi:\n\n" : "An error occurred:\n\n") + e.Exception.Message;
                try { MessageBox.Show(msg, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
            };

            bool isFirstInstance = false;
            try
            {
                _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out isFirstInstance);
            }
            catch (UnauthorizedAccessException)
            {
                // Another elevated instance owns the mutex
                isFirstInstance = false;
            }

            if (!isFirstInstance)
            {
                PostMessage(HWND_BROADCAST, WM_SHOW_FTPSYSPRO, IntPtr.Zero, IntPtr.Zero);
                _singleInstanceMutex?.Dispose();
                _singleInstanceMutex = null;
                return;
            }

            try
            {
                bool startMinimized = false;
                if (args != null)
                {
                    foreach (var a in args)
                    {
                        if (string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(a, "-m", StringComparison.OrdinalIgnoreCase))
                        {
                            startMinimized = true;
                        }
                    }
                }

                // Load UI language from shared ProgramData config (accessible to all local users)
                try
                {
                    var cfg = new ConfigStore().LoadConfig();
                    Strings.SetLanguage(cfg?.Settings?.Language ?? "en");
                }
                catch
                {
                    Strings.SetLanguage("en");
                }

                var mainForm = new MainForm(startMinimized);
                Application.Run(mainForm);
            }
            catch (Exception ex)
            {
                LogCrash("Main", ex, null);
                string msg = Strings.IsVi
                    ? "Đã xảy ra lỗi khởi động FTPSys Pro Manager:\n\n" + ex.Message
                    : "An error occurred starting FTPSys Pro Manager:\n\n" + ex.Message;
                MessageBox.Show(msg, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (_singleInstanceMutex != null)
                {
                    try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                    try { _singleInstanceMutex.Dispose(); } catch { }
                    _singleInstanceMutex = null;
                }
            }
        }

        private static void LogCrash(string source, Exception ex, string rawText)
        {
            try
            {
                var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FtpSysPro", "logs");
                if (!Directory.Exists(logDir))
                {
                    logDir = Path.GetTempPath();
                }

                var crashFile = Path.Combine(logDir, "manager-crash.log");
                var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex?.ToString() ?? rawText ?? "Unknown error"}{Environment.NewLine}";
                File.AppendAllText(crashFile, entry, Encoding.UTF8);
            }
            catch { }
        }
    }
}
