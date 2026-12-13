using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FtpSysPro.Manager.UI
{
    public static class FolderBrowserEx
    {
        public static string SelectFolder(IWin32Window owner, string initialPath = null, string title = "Chọn thư mục / Select Folder")
        {
            if (Environment.OSVersion.Version.Major >= 6)
            {
                IFileDialog dialog = null;
                IShellItem initialItem = null;
                IShellItem resultItem = null;

                try
                {
                    var dlg = new FileOpenDialogCustom();
                    dialog = (IFileDialog)dlg;

                    dialog.GetOptions(out uint options);
                    dialog.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
                    dialog.SetTitle(title);

                    if (!string.IsNullOrWhiteSpace(initialPath))
                    {
                        var trimmedInit = initialPath.Trim();
                        // Avoid blocking UI thread with Directory.Exists on potentially unreachable UNC paths
                        bool isUnc = trimmedInit.StartsWith(@"\\", StringComparison.Ordinal);
                        try
                        {
                            if (isUnc || Directory.Exists(trimmedInit))
                            {
                                var normalizedInit = isUnc ? trimmedInit : Path.GetFullPath(trimmedInit);
                                SHCreateItemFromParsingName(normalizedInit, IntPtr.Zero, typeof(IShellItem).GUID, out initialItem);
                                if (initialItem != null)
                                {
                                    dialog.SetFolder(initialItem);
                                }
                            }
                        }
                        catch
                        {
                            // Invalid initial path should not abort the modern IFileDialog
                        }
                    }

                    var hr = dialog.Show(owner != null ? owner.Handle : IntPtr.Zero);
                    if (hr == 0) // S_OK
                    {
                        try { dialog.GetResult(out resultItem); } catch { }
                        if (resultItem == null)
                        {
                            try { dialog.GetFolder(out resultItem); } catch { }
                        }
                        if (resultItem == null)
                        {
                            try { dialog.GetCurrentSelection(out resultItem); } catch { }
                        }

                        if (resultItem != null)
                        {
                            string path = null;
                            try { resultItem.GetDisplayName(SIGDN_FILESYSPATH, out path); } catch { }
                            if (string.IsNullOrEmpty(path))
                            {
                                try { resultItem.GetDisplayName(SIGDN_DESKTOPABSOLUTEPARSING, out path); } catch { }
                            }

                            if (!string.IsNullOrEmpty(path))
                            {
                                return NormalizeDrivePath(path);
                            }
                        }
                    }
                    return null;
                }
                catch
                {
                    // Fall back to standard FolderBrowserDialog only if IFileDialog itself fails
                }
                finally
                {
                    if (resultItem != null)
                    {
                        try { Marshal.FinalReleaseComObject(resultItem); } catch { }
                    }
                    if (initialItem != null)
                    {
                        try { Marshal.FinalReleaseComObject(initialItem); } catch { }
                    }
                    if (dialog != null)
                    {
                        try { Marshal.FinalReleaseComObject(dialog); } catch { }
                    }
                }
            }

            using (var fbd = new FolderBrowserDialog
            {
                Description = title,
                SelectedPath = initialPath ?? string.Empty,
                ShowNewFolderButton = true,
                RootFolder = Environment.SpecialFolder.MyComputer
            })
            {
                if (fbd.ShowDialog(owner) == DialogResult.OK)
                {
                    return NormalizeDrivePath(fbd.SelectedPath);
                }
            }
            return null;
        }

        private static string NormalizeDrivePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            path = path.Trim();
            if (path.Length == 2 && char.IsLetter(path[0]) && path[1] == ':')
            {
                return path + "\\";
            }
            return path;
        }

        #region COM Interop for IFileDialog
        private const uint FOS_PICKFOLDERS = 0x00000020;
        private const uint FOS_FORCEFILESYSTEM = 0x00000040;
        private const uint FOS_PATHMUSTEXIST = 0x00000800;
        private const uint SIGDN_FILESYSPATH = 0x80058000;
        private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

        [ComImport]
        [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogCustom { }

        [ComImport]
        [Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show([In] IntPtr parent);
            void SetFileTypes([In] uint cFileTypes, [In] IntPtr rgFilterSpec);
            void SetFileTypeIndex([In] uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise([In] IntPtr pfde, out uint pdwCookie);
            void Unadvise([In] uint dwCookie);
            void SetOptions([In] uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder([In] IShellItem psi);
            void SetFolder([In] IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([In, MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([In, MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([In, MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
            void AddPlace([In] IShellItem psi, int fdap);
            void SetDefaultExtension([In, MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close([MarshalAs(UnmanagedType.Error)] int hr);
            void SetClientGuid([In] ref Guid guid);
            void ClearClientData();
            void SetFilter([In] IntPtr pFilter);
        }

        [ComImport]
        [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler([In] IntPtr pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName([In] uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            void GetAttributes([In] uint sfgaoMask, out uint psfgaoAttribs);
            void Compare([In] IShellItem psi, [In] uint hint, out int piOrder);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(
            [In, MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            [In] IntPtr pbc,
            [In, MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            [Out, MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);
        #endregion
    }
}
