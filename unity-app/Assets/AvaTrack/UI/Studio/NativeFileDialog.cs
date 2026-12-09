using System;
using System.Runtime.InteropServices;

namespace AvaTrack.UI.Studio
{
    /// <summary>
    /// Win32 "Open File" dialog (comdlg32 <c>GetOpenFileNameW</c>). Unity players ship no file picker and the
    /// app is Windows-only (Spout2 / D3D11), so a direct P/Invoke avoids pulling in a plugin.
    /// </summary>
    public static class NativeFileDialog
    {
        public const string AvatarFilter = "Avatars (*.vrm;*.avatrack)\0*.vrm;*.avatrack\0All files (*.*)\0*.*\0\0";

        public static bool IsSupported =>
            Environment.OSVersion.Platform == PlatformID.Win32NT;

        /// <summary>Shows the dialog modally. Returns the chosen path, or null if cancelled or unsupported.</summary>
        public static string OpenFile(string title, string filter = AvatarFilter)
        {
            if (!IsSupported)
            {
                return null;
            }

            const int bufferChars = 2048;
            IntPtr fileBuffer = Marshal.AllocHGlobal(bufferChars * 2);
            try
            {
                Marshal.Copy(new byte[bufferChars * 2], 0, fileBuffer, bufferChars * 2);

                var ofn = new OpenFileName
                {
                    lStructSize = Marshal.SizeOf<OpenFileName>(),
                    hwndOwner = GetActiveWindow(),
                    lpstrFilter = filter,
                    lpstrFile = fileBuffer,
                    nMaxFile = bufferChars,
                    lpstrTitle = title,
                    Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER,
                };

                return GetOpenFileNameW(ref ofn) ? Marshal.PtrToStringUni(fileBuffer) : null;
            }
            catch (DllNotFoundException)
            {
                return null;
            }
            catch (EntryPointNotFoundException)
            {
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(fileBuffer);
            }
        }

        /// <summary>Shows the Windows folder picker. Returns the chosen folder, or null if cancelled or unsupported.</summary>
        public static string PickFolder(string title)
        {
            if (!IsSupported)
            {
                return null;
            }

            IntPtr pidl = IntPtr.Zero;
            IntPtr path = Marshal.AllocHGlobal(MaxPathChars * 2);
            try
            {
                var info = new BrowseInfo
                {
                    hwndOwner = GetActiveWindow(),
                    lpszTitle = title,
                    ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE | BIF_NONEWFOLDERBUTTON,
                };

                pidl = SHBrowseForFolderW(ref info);
                if (pidl == IntPtr.Zero || !SHGetPathFromIDListW(pidl, path))
                {
                    return null;
                }

                string result = Marshal.PtrToStringUni(path);
                return string.IsNullOrEmpty(result) ? null : result;
            }
            catch (DllNotFoundException)
            {
                return null;
            }
            catch (EntryPointNotFoundException)
            {
                return null;
            }
            finally
            {
                if (pidl != IntPtr.Zero) CoTaskMemFree(pidl);
                Marshal.FreeHGlobal(path);
            }
        }

        private const int MaxPathChars = 1024;
        private const uint BIF_RETURNONLYFSDIRS = 0x00000001;
        private const uint BIF_NEWDIALOGSTYLE = 0x00000040;
        private const uint BIF_NONEWFOLDERBUTTON = 0x00000200;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BrowseInfo
        {
            public IntPtr hwndOwner;
            public IntPtr pidlRoot;
            public IntPtr pszDisplayName;
            public string lpszTitle;
            public uint ulFlags;
            public IntPtr lpfn;
            public IntPtr lParam;
            public int iImage;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHBrowseForFolderW(ref BrowseInfo info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SHGetPathFromIDListW(IntPtr pidl, IntPtr pszPath);

        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr ptr);

        private const int OFN_FILEMUSTEXIST = 0x00001000;
        private const int OFN_PATHMUSTEXIST = 0x00000800;
        private const int OFN_NOCHANGEDIR = 0x00000008;
        private const int OFN_EXPLORER = 0x00080000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OpenFileName
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public string lpstrFilter;
            public string lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public string lpstrFileTitle;
            public int nMaxFileTitle;
            public string lpstrInitialDir;
            public string lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public string lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public string lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int FlagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetOpenFileNameW(ref OpenFileName ofn);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();
    }
}
