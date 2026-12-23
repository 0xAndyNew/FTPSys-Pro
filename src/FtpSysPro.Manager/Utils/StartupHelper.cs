using System;
using System.Diagnostics;
using System.Windows.Forms;
using FtpSysPro.Core.Config;
using Microsoft.Win32;

namespace FtpSysPro.Manager.Utils
{
    public static class StartupHelper
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppRunName = "FTPSys Pro Manager";

        public static bool IsRunAtStartup()
        {
            try
            {
                if (StartupTaskHelper.ScheduledTaskExists(StartupTaskHelper.PrimaryTaskName))
                    return true;

                using (var key = Registry.LocalMachine.OpenSubKey(RunKeyPath, false))
                {
                    var val = key?.GetValue(AppRunName) as string;
                    if (!string.IsNullOrWhiteSpace(val))
                        return true;
                }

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
            // Clean up legacy per-user HKCU\Run entry so users don't get duplicate tray instances
            DeleteLegacyCurrentUserRunValue();

            if (enable)
            {
                string exePath = Application.ExecutablePath;
                if (StartupTaskHelper.ConfigureAllUsersStartupTask(exePath, enable: true, minimized: minimized))
                    return;

                // Fallback when running offline without Administrator privileges: per-user HKCU\Run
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
            else
            {
                StartupTaskHelper.DeleteStartupTasks();
            }
        }

        public static void DeleteLegacyCurrentUserRunValue()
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
                Debug.WriteLine("[StartupHelper] DeleteLegacyCurrentUserRunValue failed: " + ex.Message);
            }
        }
    }
}
