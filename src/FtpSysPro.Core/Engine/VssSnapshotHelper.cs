using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace FtpSysPro.Core.Engine
{
    /// <summary>
    /// Manages Volume Shadow Copy (VSS) snapshots using WMI Win32_ShadowCopy (primary, language-neutral,
    /// works on both Windows Client and Server) with vssadmin fallback.
    /// Uses native Win32 CreateSymbolicLinkW / RemoveDirectoryW to mount and unmount shadow volumes safely
    /// without invoking cmd.exe (zero command-injection risk) and guarantees shadow deletion on Dispose.
    /// </summary>
    public class VssSnapshotContext : IDisposable
    {
        private readonly List<string> _createdShadowIds = new List<string>();
        private readonly Dictionary<string, string> _volumeToShadowPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _createdSymlinks = new List<string>();
        private readonly string _tempMountDir;
        private bool _disposed;

        public bool IsActive => _volumeToShadowPath.Count > 0;
        public List<string> Warnings { get; } = new List<string>();

        public VssSnapshotContext(string tempBaseDir = null)
        {
            var baseDir = string.IsNullOrWhiteSpace(tempBaseDir)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FtpSysPro", "temp")
                : tempBaseDir;
            _tempMountDir = Path.Combine(baseDir, "vss_mounts_" + Guid.NewGuid().ToString("N"));
        }

        public bool TryInitializeForDirectories(IEnumerable<string> directories)
        {
            if (directories == null) return false;

            var uniqueVolumes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in directories)
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    var root = Path.GetPathRoot(Path.GetFullPath(dir));
                    if (!string.IsNullOrEmpty(root) && !root.StartsWith(@"\\") && root.Length >= 2 && root[1] == ':')
                    {
                        uniqueVolumes.Add(root.TrimEnd('\\'));
                    }
                }
                catch { }
            }

            if (uniqueVolumes.Count == 0)
                return false;

            try
            {
                Directory.CreateDirectory(_tempMountDir);

                foreach (var vol in uniqueVolumes)
                {
                    try
                    {
                        CreateShadowCopyForVolume(vol);
                    }
                    catch (Exception ex)
                    {
                        Warnings.Add($"Không thể tạo VSS shadow copy cho ổ '{vol}': {ex.Message}. Sẽ đọc file trực tiếp.");
                    }
                }

                return _volumeToShadowPath.Count > 0;
            }
            catch (Exception ex)
            {
                Warnings.Add($"Lỗi khởi tạo VSS: {ex.Message}");
                return false;
            }
        }

        private void CreateShadowCopyForVolume(string volumeDrive)
        {
            var volLetter = volumeDrive.TrimEnd('\\').Substring(0, 1);

            string shadowDevice = null;
            string shadowId = null;

            // Strategy 1 (Primary): WMI Win32_ShadowCopy - works on Windows Client & Server, language-independent
            if (TryCreateShadowCopyWmi(volLetter, out var wmiId, out var wmiDevice))
            {
                shadowId = wmiId;
                shadowDevice = wmiDevice;
            }

            // Strategy 2 (Fallback): native vssadmin.exe (Windows Server) with deadlock-safe async stdout/stderr
            if (string.IsNullOrEmpty(shadowDevice))
            {
                TryCreateShadowCopyVssAdmin(volLetter, out shadowId, out shadowDevice);
            }

            if (string.IsNullOrEmpty(shadowDevice))
            {
                throw new InvalidOperationException($"VSS shadow copy creation is not supported or access denied for volume '{volumeDrive}'.");
            }

            if (!string.IsNullOrEmpty(shadowId))
            {
                _createdShadowIds.Add(shadowId);
            }

            // Mount shadow volume using Win32 CreateSymbolicLinkW (never invokes cmd.exe)
            var linkPath = Path.Combine(_tempMountDir, "vol_" + volLetter);
            var target = shadowDevice.EndsWith(@"\", StringComparison.Ordinal) ? shadowDevice : shadowDevice + @"\";
            if (!TryCreateDirectorySymlink(linkPath, target, out int win32Err))
            {
                // Clean up newly created shadow copy immediately if mounting fails so it doesn't leak
                if (!string.IsNullOrEmpty(shadowId))
                {
                    DeleteShadowCopySafe(shadowId);
                    _createdShadowIds.Remove(shadowId);
                }
                throw new Win32Exception(win32Err, $"Failed to mount VSS symlink '{linkPath}' -> '{target}' (Win32 error {win32Err}).");
            }

            _createdSymlinks.Add(linkPath);
            _volumeToShadowPath[volumeDrive] = linkPath;
        }

        private static bool TryCreateShadowCopyWmi(string volLetter, out string shadowId, out string shadowDevice)
        {
            shadowId = null;
            shadowDevice = null;
            try
            {
                var volPath = volLetter + @":\";
                using (var shadowClass = new ManagementClass("Win32_ShadowCopy"))
                {
                    var inParams = shadowClass.GetMethodParameters("Create");
                    inParams["Volume"] = volPath;
                    inParams["Context"] = "ClientAccessible";

                    using (var outParams = shadowClass.InvokeMethod("Create", inParams, null))
                    {
                        if (outParams != null)
                        {
                            var retVal = Convert.ToUInt32(outParams["ReturnValue"]);
                            if (retVal == 0)
                            {
                                shadowId = outParams["ShadowID"]?.ToString();
                                if (!string.IsNullOrEmpty(shadowId) && IsValidGuidBraced(shadowId))
                                {
                                    using (var searcher = new ManagementObjectSearcher($"SELECT DeviceObject FROM Win32_ShadowCopy WHERE ID = '{shadowId}'"))
                                    using (var results = searcher.Get())
                                    {
                                        foreach (ManagementObject obj in results)
                                        {
                                            using (obj)
                                            {
                                                var dev = obj["DeviceObject"]?.ToString();
                                                if (!string.IsNullOrEmpty(dev))
                                                {
                                                    shadowDevice = dev;
                                                    return true;
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        private static void TryCreateShadowCopyVssAdmin(string volLetter, out string shadowId, out string shadowDevice)
        {
            shadowId = null;
            shadowDevice = null;
            try
            {
                var vssAdminPath = GetVssAdminPath();
                if (!File.Exists(vssAdminPath))
                    return;

                var psi = new ProcessStartInfo
                {
                    FileName = vssAdminPath,
                    Arguments = $"create shadow /for={volLetter}:",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                var stdout = new StringBuilder();
                var stderr = new StringBuilder();

                using (var proc = new Process { StartInfo = psi })
                {
                    proc.OutputDataReceived += (s, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
                    proc.ErrorDataReceived += (s, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };

                    if (!proc.Start()) return;
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    if (!proc.WaitForExit(60000))
                    {
                        try { proc.Kill(); } catch { }
                        return;
                    }

                    // Ensure async output buffers finish flushing
                    proc.WaitForExit();

                    if (proc.ExitCode == 0)
                    {
                        var output = stdout.ToString();
                        var match = Regex.Match(output, @"(\\\\(\?|.)\\GLOBALROOT\\Device\\HarddiskVolumeShadowCopy\d+)", RegexOptions.IgnoreCase);
                        if (!match.Success)
                            match = Regex.Match(output, @"(HarddiskVolumeShadowCopy\d+)", RegexOptions.IgnoreCase);

                        if (match.Success)
                        {
                            shadowDevice = match.Value;
                            if (!shadowDevice.StartsWith(@"\\"))
                                shadowDevice = @"\\?\GLOBALROOT\Device\" + shadowDevice;

                            var idMatch = Regex.Match(output, @"\{[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}\}");
                            if (idMatch.Success)
                                shadowId = idMatch.Value;
                        }
                    }
                }
            }
            catch { }
        }

        private static string GetVssAdminPath()
        {
            // Handle WOW64 sysnative if ever launched in 32-bit process on 64-bit Windows
            if (Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess)
            {
                var sysnative = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative", "vssadmin.exe");
                if (File.Exists(sysnative))
                    return sysnative;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "vssadmin.exe");
        }

        private static bool IsValidGuidBraced(string value)
        {
            return !string.IsNullOrEmpty(value) &&
                   Regex.IsMatch(value, @"^\{[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}\}$");
        }

        private static bool TryCreateDirectorySymlink(string linkPath, string targetPath, out int win32Error)
        {
            win32Error = 0;
            // Try standard directory symlink flag first (elevated/SYSTEM)
            if (CreateSymbolicLinkW(linkPath, targetPath, SYMBOLIC_LINK_FLAG_DIRECTORY))
                return true;

            win32Error = Marshal.GetLastWin32Error();
            // Fallback with unprivileged developer-mode flag (Windows 10+)
            if (CreateSymbolicLinkW(linkPath, targetPath, SYMBOLIC_LINK_FLAG_DIRECTORY | SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE))
            {
                win32Error = 0;
                return true;
            }

            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        /// <summary>
        /// Maps an original file or directory path (e.g. C:\Data\db.mdf or C:\Data) to its VSS shadow copy path if active.
        /// </summary>
        public string MapPathToShadow(string originalPath)
        {
            if (string.IsNullOrEmpty(originalPath) || _volumeToShadowPath.Count == 0)
                return originalPath;

            try
            {
                var full = Path.GetFullPath(originalPath);
                var root = Path.GetPathRoot(full)?.TrimEnd('\\');
                if (string.IsNullOrEmpty(root))
                    return originalPath;

                if (_volumeToShadowPath.TryGetValue(root, out var shadowMount))
                {
                    var relative = full.Substring(root.Length).TrimStart('\\');
                    var mapped = string.IsNullOrEmpty(relative) ? shadowMount : Path.Combine(shadowMount, relative);
                    if (File.Exists(mapped) || Directory.Exists(mapped))
                    {
                        return mapped;
                    }
                }
            }
            catch { }

            return originalPath;
        }

        private static void DeleteShadowCopySafe(string shadowId)
        {
            if (string.IsNullOrEmpty(shadowId) || !IsValidGuidBraced(shadowId))
                return;

            // Primary: Delete via WMI Win32_ShadowCopy (works on Client + Server, no vssadmin/WOW64 issues)
            try
            {
                using (var searcher = new ManagementObjectSearcher($"SELECT * FROM Win32_ShadowCopy WHERE ID = '{shadowId}'"))
                using (var results = searcher.Get())
                {
                    bool deleted = false;
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            obj.Delete();
                            deleted = true;
                        }
                    }
                    if (deleted) return;
                }
            }
            catch { }

            // Fallback: vssadmin delete shadows
            try
            {
                var vssAdminPath = GetVssAdminPath();
                if (!File.Exists(vssAdminPath)) return;

                var psi = new ProcessStartInfo
                {
                    FileName = vssAdminPath,
                    Arguments = $"delete shadows /shadow={shadowId} /quiet",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    p?.WaitForExit(15000);
                }
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 1. Remove directory symlinks using Win32 RemoveDirectoryW (never follows symlink target)
            bool allSymlinksRemoved = true;
            foreach (var link in _createdSymlinks)
            {
                try
                {
                    if (Directory.Exists(link))
                    {
                        if (!RemoveDirectoryW(link))
                        {
                            allSymlinksRemoved = false;
                        }
                    }
                }
                catch
                {
                    allSymlinksRemoved = false;
                }
            }

            // 2. Delete all created shadow copies
            foreach (var shadowId in _createdShadowIds)
            {
                DeleteShadowCopySafe(shadowId);
            }

            // 3. Remove temp mount directory ONLY if all symlinks were safely unmounted
            if (allSymlinksRemoved)
            {
                try
                {
                    if (Directory.Exists(_tempMountDir))
                        Directory.Delete(_tempMountDir, false);
                }
                catch { }
            }
        }

        #region Win32 P/Invoke
        private const uint SYMBOLIC_LINK_FLAG_DIRECTORY = 0x1;
        private const uint SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE = 0x2;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool CreateSymbolicLinkW(string lpSymlinkFileName, string lpTargetFileName, uint dwFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveDirectoryW(string lpPathName);
        #endregion
    }
}
