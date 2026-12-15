using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace SummerSync.Unity.Players
{
    /// <summary>
    /// Opens the OS file picker on a background STA thread using Win32 GetOpenFileNameW (supported on Windows and
    /// Wine/Proton) without blocking Unity's main thread or altering the working directory.
    /// </summary>
    internal static class FilePicker
    {
        private const int MaxFileChars = 4096;
        private const int OfnNoChangeDir = 0x00000008;
        private const int OfnPathMustExist = 0x00000800;
        private const int OfnFileMustExist = 0x00001000;
        private const int OfnExplorer = 0x00080000;

        private const string ImageFilter = "Image files (*.png;*.jpg;*.jpeg)\0*.png;*.jpg;*.jpeg\0All files (*.*)\0*.*\0\0";

        private static int open;

        [StructLayout(LayoutKind.Sequential)]
        private struct OpenFileName
        {
            public int lStructSize;
            public IntPtr hwndOwner;
            public IntPtr hInstance;
            public IntPtr lpstrFilter;
            public IntPtr lpstrCustomFilter;
            public int nMaxCustFilter;
            public int nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public IntPtr lpstrFileTitle;
            public int nMaxFileTitle;
            public IntPtr lpstrInitialDir;
            public IntPtr lpstrTitle;
            public int Flags;
            public short nFileOffset;
            public short nFileExtension;
            public IntPtr lpstrDefExt;
            public IntPtr lCustData;
            public IntPtr lpfnHook;
            public IntPtr lpTemplateName;
            public IntPtr pvReserved;
            public int dwReserved;
            public int FlagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetOpenFileNameW(ref OpenFileName ofn);

        [DllImport("comdlg32.dll")]
        private static extern int CommDlgExtendedError();

        public static bool OpenImage(string initialDirectory, Action<string> onSelected, Action<string> onFailed)
        {
            if (Interlocked.CompareExchange(ref open, 1, 0) != 0)
            {
                return false;
            }

            var thread = new Thread(() => RunDialog(initialDirectory, onSelected, onFailed))
            {
                IsBackground = true
            };
            try
            {
                thread.SetApartmentState(ApartmentState.STA);
            }
            catch (Exception)
            {
                // Non-STA platforms ignore or reject STA requests; still proceed.
            }

            thread.Start();
            return true;
        }

        private static void RunDialog(string initialDirectory, Action<string> onSelected, Action<string> onFailed)
        {
            IntPtr filePtr = IntPtr.Zero;
            IntPtr filterPtr = IntPtr.Zero;
            IntPtr dirPtr = IntPtr.Zero;
            IntPtr titlePtr = IntPtr.Zero;
            try
            {
                filePtr = Marshal.AllocHGlobal(MaxFileChars * 2);
                Marshal.WriteInt16(filePtr, 0, 0);

                char[] filterChars = ImageFilter.ToCharArray();
                filterPtr = Marshal.AllocHGlobal(filterChars.Length * 2);
                Marshal.Copy(filterChars, 0, filterPtr, filterChars.Length);

                if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory))
                {
                    dirPtr = Marshal.StringToHGlobalUni(initialDirectory);
                }

                titlePtr = Marshal.StringToHGlobalUni("Select custom pee image");

                var ofn = new OpenFileName
                {
                    lStructSize = Marshal.SizeOf(typeof(OpenFileName)),
                    hwndOwner = IntPtr.Zero,
                    lpstrFilter = filterPtr,
                    nFilterIndex = 1,
                    lpstrFile = filePtr,
                    nMaxFile = MaxFileChars,
                    lpstrInitialDir = dirPtr,
                    lpstrTitle = titlePtr,
                    Flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir
                };

                if (GetOpenFileNameW(ref ofn))
                {
                    string selected = Marshal.PtrToStringUni(filePtr);
                    if (!string.IsNullOrEmpty(selected) && onSelected != null)
                    {
                        onSelected(selected);
                    }
                    else if (onFailed != null)
                    {
                        onFailed(null);
                    }
                }
                else
                {
                    int err = CommDlgExtendedError();
                    if (onFailed != null)
                    {
                        onFailed(err == 0 ? null : "File dialog error 0x" + err.ToString("X"));
                    }
                }
            }
            catch (Exception exception)
            {
                if (onFailed != null)
                {
                    onFailed(exception.Message);
                }
            }
            finally
            {
                if (filePtr != IntPtr.Zero) Marshal.FreeHGlobal(filePtr);
                if (filterPtr != IntPtr.Zero) Marshal.FreeHGlobal(filterPtr);
                if (dirPtr != IntPtr.Zero) Marshal.FreeHGlobal(dirPtr);
                if (titlePtr != IntPtr.Zero) Marshal.FreeHGlobal(titlePtr);
                Interlocked.Exchange(ref open, 0);
            }
        }
    }
}
