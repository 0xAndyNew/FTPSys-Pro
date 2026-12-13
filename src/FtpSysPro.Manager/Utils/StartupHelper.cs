using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FtpSysPro.Manager.Utils
{
    public static class StartupHelper
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppRunName = "FTPSys Pro Manager";
        private const string PrimaryTaskName = "FTPSys Pro Manager Startup";
        private const string LegacyTaskName = "FtpSysPro Manager Startup";

        public static bool IsRunAtStartup()
        {
            try
            {
                if (ScheduledTaskExists(PrimaryTaskName))
                    return true;

                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    var val = key?.GetValue(AppRunName) as string;
                    return !string.IsNullOrWhiteSpace(val);
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetRunAtStartup(bool enable, bool minimized = true)
        {
            // Clean up legacy HKCU\Run entry (Windows Explorer silently skips requireAdministrator EXEs in Run key)
            DeleteRegistryRunValue();

            if (enable)
            {
                string exePath = Application.ExecutablePath;
                string tr = minimized ? $"\\\"{exePath}\\\" --minimized" : $"\\\"{exePath}\\\"";

                // Use Task Scheduler with /RL HIGHEST so elevated Manager auto-starts smoothly at logon without UAC block
                int exitCode = RunSchtasks($"/Create /TN \"{PrimaryTaskName}\" /SC ONLOGON /RL HIGHEST /TR \"{tr}\" /F");
                if (exitCode != 0)
                {
                    // Fallback to HKCU\Run if Task Scheduler is unavailable
                    try
                    {
                        using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                        {
                            if (key != null)
                            {
                                string val = minimized ? $"\"{exePath}\" --minimized" : $"\"{exePath}\"";
                                key.SetValue(AppRunName, val);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[StartupHelper] Registry fallback failed: " + ex.Message);
                    }
                }

                // Remove old duplicate task name if present
                if (ScheduledTaskExists(LegacyTaskName))
                {
                    RunSchtasks($"/Delete /TN \"{LegacyTaskName}\" /F");
                }
            }
            else
            {
                if (ScheduledTaskExists(PrimaryTaskName))
                {
                    RunSchtasks($"/Delete /TN \"{PrimaryTaskName}\" /F");
                }
                if (ScheduledTaskExists(LegacyTaskName))
                {
                    RunSchtasks($"/Delete /TN \"{LegacyTaskName}\" /F");
                }
            }
        }

        private static void DeleteRegistryRunValue()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key?.GetValue(AppRunName) != null)
                    {
                        key.DeleteValue(AppRunName, false);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StartupHelper] DeleteRegistryRunValue failed: " + ex.Message);
            }
        }

        private static bool ScheduledTaskExists(string taskName)
        {
            return RunSchtasks($"/Query /TN \"{taskName}\"") == 0;
        }

        private static int RunSchtasks(string arguments)
        {
            try
            {
                var schtasksPath = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
                var psi = new ProcessStartInfo
                {
                    FileName = schtasksPath,
                    Arguments = arguments,
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return -1;
                    p.WaitForExit(10000);
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StartupHelper] schtasks failed: " + ex.Message);
                return -1;
            }
        }
    }
}
