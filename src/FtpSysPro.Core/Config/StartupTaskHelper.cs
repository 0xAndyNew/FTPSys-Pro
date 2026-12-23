using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;

namespace FtpSysPro.Core.Config
{
    /// <summary>
    /// Manages the machine-wide Windows Task Scheduler entry that starts FTPSys Pro Manager
    /// in the interactive desktop session for any user who logs on (BUILTIN\Users, S-1-5-32-545).
    /// Because the task uses GroupId rather than a specific user SID, it continues working for all
    /// users even if the installing user account is later deleted.
    /// </summary>
    public static class StartupTaskHelper
    {
        public const string PrimaryTaskName = "FTPSys Pro Manager Startup";
        public const string LegacyTaskName = "FtpSysPro Manager Startup";
        public const string BuiltinUsersGroupSid = "S-1-5-32-545";

        public static string ResolveSiblingManagerExePath()
        {
            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe))
            {
                try
                {
                    using (var proc = Process.GetCurrentProcess())
                    {
                        currentExe = proc.MainModule?.FileName;
                    }
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(currentExe))
                return null;

            var dir = Path.GetDirectoryName(currentExe);
            if (string.IsNullOrWhiteSpace(dir))
                return null;

            var candidate = Path.Combine(dir, "FtpSysPro.Manager.exe");
            return File.Exists(candidate) ? candidate : null;
        }

        public static string BuildAllUsersTaskXml(string managerExePath, bool minimized = true)
        {
            if (string.IsNullOrWhiteSpace(managerExePath))
                throw new ArgumentException("Manager executable path is required.", nameof(managerExePath));

            var fullExePath = Path.GetFullPath(managerExePath);
            var workingDir = Path.GetDirectoryName(fullExePath) ?? string.Empty;

            var escapedExe = SecurityElement.Escape(fullExePath);
            var escapedWorkDir = SecurityElement.Escape(workingDir);

            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
            sb.AppendLine("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
            sb.AppendLine("  <RegistrationInfo>");
            sb.AppendLine("    <Description>Automatically starts FTPSys Pro Manager in the system tray for all users at logon.</Description>");
            sb.AppendLine("  </RegistrationInfo>");
            sb.AppendLine("  <Triggers>");
            sb.AppendLine("    <LogonTrigger>");
            sb.AppendLine("      <Enabled>true</Enabled>");
            sb.AppendLine("    </LogonTrigger>");
            sb.AppendLine("  </Triggers>");
            sb.AppendLine("  <Principals>");
            sb.AppendLine("    <Principal id=\"Author\">");
            sb.AppendLine($"      <GroupId>{BuiltinUsersGroupSid}</GroupId>");
            sb.AppendLine("      <RunLevel>LeastPrivilege</RunLevel>");
            sb.AppendLine("    </Principal>");
            sb.AppendLine("  </Principals>");
            sb.AppendLine("  <Settings>");
            sb.AppendLine("    <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>");
            sb.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            sb.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            sb.AppendLine("    <AllowHardTerminate>true</AllowHardTerminate>");
            sb.AppendLine("    <StartWhenAvailable>false</StartWhenAvailable>");
            sb.AppendLine("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
            sb.AppendLine("    <IdleSettings>");
            sb.AppendLine("      <StopOnIdleEnd>false</StopOnIdleEnd>");
            sb.AppendLine("      <RestartOnIdle>false</RestartOnIdle>");
            sb.AppendLine("    </IdleSettings>");
            sb.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
            sb.AppendLine("    <Enabled>true</Enabled>");
            sb.AppendLine("    <Hidden>false</Hidden>");
            sb.AppendLine("    <RunOnlyIfIdle>false</RunOnlyIfIdle>");
            sb.AppendLine("    <WakeToRun>false</WakeToRun>");
            sb.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            sb.AppendLine("    <Priority>7</Priority>");
            sb.AppendLine("  </Settings>");
            sb.AppendLine("  <Actions Context=\"Author\">");
            sb.AppendLine("    <Exec>");
            sb.AppendLine($"      <Command>{escapedExe}</Command>");
            if (minimized)
            {
                sb.AppendLine("      <Arguments>--minimized</Arguments>");
            }
            if (!string.IsNullOrEmpty(escapedWorkDir))
            {
                sb.AppendLine($"      <WorkingDirectory>{escapedWorkDir}</WorkingDirectory>");
            }
            sb.AppendLine("    </Exec>");
            sb.AppendLine("  </Actions>");
            sb.AppendLine("</Task>");
            return sb.ToString();
        }

        public static bool ConfigureAllUsersStartupTask(string managerExePath, bool enable, bool minimized = true)
        {
            if (!enable)
            {
                DeleteStartupTasks();
                return true;
            }

            if (string.IsNullOrWhiteSpace(managerExePath))
                return false;

            string tempXmlPath = null;
            try
            {
                var xml = BuildAllUsersTaskXml(managerExePath, minimized);
                tempXmlPath = Path.Combine(Path.GetTempPath(), $"FtpSysPro_StartupTask_{Guid.NewGuid():N}.xml");
                // UTF-16 LE with BOM matches Windows Task Scheduler's native export format
                File.WriteAllText(tempXmlPath, xml, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));

                int exitCode = RunSchtasks($"/Create /TN \"{PrimaryTaskName}\" /XML \"{tempXmlPath}\" /F");

                if (ScheduledTaskExists(LegacyTaskName))
                {
                    RunSchtasks($"/Delete /TN \"{LegacyTaskName}\" /F");
                }

                return exitCode == 0;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[StartupTaskHelper] ConfigureAllUsersStartupTask failed: " + ex.Message);
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempXmlPath))
                {
                    try { if (File.Exists(tempXmlPath)) File.Delete(tempXmlPath); } catch { }
                }
            }
        }

        public static void DeleteStartupTasks()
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

        public static bool ScheduledTaskExists(string taskName = PrimaryTaskName)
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
                Debug.WriteLine("[StartupTaskHelper] schtasks failed: " + ex.Message);
                return -1;
            }
        }
    }
}
