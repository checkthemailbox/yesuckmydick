using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace SummerSync.Unity.Players
{
    /// <summary>
    /// Opens the OS file picker on a background STA thread using Win32 GetOpenFileNameW (supported on Windows and
    /// Wine/Proton/GE-Proton) without blocking Unity's main thread or altering the working directory, and resolves
    /// default Linux user paths when running under Proton/Wine.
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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string lpModuleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        public static bool IsPureUnix
        {
            get
            {
                int platform = (int)Environment.OSVersion.Platform;
                return platform == 4 || platform == 6 || platform == 128;
            }
        }

        public static bool IsLinuxOrProton()
        {
            if (IsPureUnix)
            {
                return true;
            }

            try
            {
                IntPtr ntdll = GetModuleHandleW("ntdll.dll");
                if (ntdll != IntPtr.Zero && GetProcAddress(ntdll, "wine_get_version") != IntPtr.Zero)
                {
                    return true;
                }
            }
            catch (Exception)
            {
            }

            string[] envVars =
            {
                "STEAM_COMPAT_DATA_PATH",
                "WINEPREFIX",
                "PROTON_VERSION",
                "STEAM_COMPAT_CLIENT_INSTALL_PATH",
                "WINEFSYNC",
                "WINEESYNC",
            };
            for (int i = 0; i < envVars.Length; i++)
            {
                try
                {
                    if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(envVars[i])))
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                }
            }

            try
            {
                return Directory.Exists(@"Z:\home") && Directory.Exists(@"Z:\usr");
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string FindLinuxHomeInWine(string dataPath)
        {
            try
            {
                string home = Environment.GetEnvironmentVariable("HOME");
                if (!string.IsNullOrEmpty(home) && home.StartsWith("/", StringComparison.Ordinal))
                {
                    string mapped = ToWineZPath(home);
                    if (Directory.Exists(mapped))
                    {
                        return mapped;
                    }
                }
            }
            catch (Exception)
            {
            }

            string[] pathHints =
            {
                dataPath,
                SafeEnv("STEAM_COMPAT_DATA_PATH"),
                SafeEnv("WINEPREFIX"),
            };
            for (int i = 0; i < pathHints.Length; i++)
            {
                string home = ExtractWineHomePrefix(pathHints[i]);
                if (home != null && Directory.Exists(home))
                {
                    return home;
                }
            }

            string[] userVars = { "USER", "LOGNAME", "USERNAME" };
            for (int i = 0; i < userVars.Length; i++)
            {
                string user = SafeEnv(userVars[i]);
                if (string.IsNullOrEmpty(user)
                    || string.Equals(user, "steamuser", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(user, "root", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string candidate = @"Z:\home\" + user;
                if (SafeDirExists(candidate))
                {
                    return candidate;
                }
            }

            try
            {
                if (Directory.Exists(@"Z:\home"))
                {
                    string[] dirs = Directory.GetDirectories(@"Z:\home");
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        string name = Path.GetFileName(dirs[i]);
                        if (!string.Equals(name, "steamuser", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(name, "lost+found", StringComparison.OrdinalIgnoreCase))
                        {
                            return dirs[i];
                        }
                    }
                }
            }
            catch (Exception)
            {
            }

            return null;
        }

        public static string DefaultBrowseDirectory(string dataPath, string fallbackFolder)
        {
            if (IsLinuxOrProton())
            {
                if (IsPureUnix)
                {
                    string home = SafeEnv("HOME");
                    if (!string.IsNullOrEmpty(home))
                    {
                        string[] sub = { "Pictures", "Downloads", "Desktop" };
                        for (int i = 0; i < sub.Length; i++)
                        {
                            string candidate = Path.Combine(home, sub[i]);
                            if (SafeDirExists(candidate)) return candidate;
                        }

                        if (SafeDirExists(home)) return home;
                    }
                }
                else
                {
                    string linuxHome = FindLinuxHomeInWine(dataPath);
                    if (!string.IsNullOrEmpty(linuxHome))
                    {
                        string xdgPictures = ReadXdgPicturesDir(linuxHome);
                        if (!string.IsNullOrEmpty(xdgPictures) && SafeDirExists(xdgPictures))
                        {
                            return xdgPictures;
                        }

                        string[] sub = { "Pictures", "Downloads", "Desktop" };
                        for (int i = 0; i < sub.Length; i++)
                        {
                            string candidate = Path.Combine(linuxHome, sub[i]);
                            if (SafeDirExists(candidate)) return candidate;
                        }

                        if (SafeDirExists(linuxHome)) return linuxHome;
                    }

                    if (SafeDirExists(@"Z:\home")) return @"Z:\home";
                }
            }
            else
            {
                try
                {
                    string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    if (!string.IsNullOrEmpty(pictures) && Directory.Exists(pictures))
                    {
                        return pictures;
                    }
                }
                catch (Exception)
                {
                }
            }

            return fallbackFolder;
        }

        public static string NormalizeUserPath(string rawPath, string dataPath)
        {
            if (string.IsNullOrEmpty(rawPath))
            {
                return string.Empty;
            }

            string path = rawPath.Trim();
            if (path.Length >= 2 && ((path[0] == '"' && path[path.Length - 1] == '"') || (path[0] == '\'' && path[path.Length - 1] == '\'')))
            {
                path = path.Substring(1, path.Length - 2).Trim();
            }

            if (path.Length == 0)
            {
                return string.Empty;
            }

            if (IsPureUnix)
            {
                if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
                {
                    string home = SafeEnv("HOME");
                    if (!string.IsNullOrEmpty(home))
                    {
                        return path.Length == 1 ? home : Path.Combine(home, path.Substring(2));
                    }
                }

                return path;
            }

            if (IsLinuxOrProton())
            {
                if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
                {
                    string linuxHome = FindLinuxHomeInWine(dataPath);
                    if (!string.IsNullOrEmpty(linuxHome))
                    {
                        if (path.Length == 1) return linuxHome;
                        return Path.Combine(linuxHome, path.Substring(2).Replace('/', '\\'));
                    }
                }
                else if (path.StartsWith("/", StringComparison.Ordinal))
                {
                    return ToWineZPath(path);
                }
            }

            return path;
        }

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

        private static string SafeEnv(string name)
        {
            try
            {
                return Environment.GetEnvironmentVariable(name);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool SafeDirExists(string path)
        {
            try
            {
                return !string.IsNullOrEmpty(path) && Directory.Exists(path);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ToWineZPath(string unixPath)
        {
            return "Z:" + unixPath.Replace('/', '\\');
        }

        private static string ExtractWineHomePrefix(string rawHint)
        {
            if (string.IsNullOrEmpty(rawHint))
            {
                return null;
            }

            string normalized = rawHint.StartsWith("/", StringComparison.Ordinal) ? ToWineZPath(rawHint) : rawHint.Replace('/', '\\');
            int idx = normalized.IndexOf(@"\home\", StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return null;
            }

            int start = idx + 6;
            if (start >= normalized.Length)
            {
                return null;
            }

            int end = normalized.IndexOf('\\', start);
            string user = end < 0 ? normalized.Substring(start) : normalized.Substring(start, end - start);
            if (string.IsNullOrEmpty(user) || string.Equals(user, "steamuser", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return @"Z:\home\" + user;
        }

        private static string ReadXdgPicturesDir(string linuxHome)
        {
            try
            {
                string dirsFile = Path.Combine(Path.Combine(linuxHome, ".config"), "user-dirs.dirs");
                if (!File.Exists(dirsFile))
                {
                    return null;
                }

                string[] lines = File.ReadAllLines(dirsFile);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line[0] == '#' || !line.StartsWith("XDG_PICTURES_DIR=", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string val = line.Substring("XDG_PICTURES_DIR=".Length).Trim();
                    if (val.Length >= 2 && val[0] == '"' && val[val.Length - 1] == '"')
                    {
                        val = val.Substring(1, val.Length - 2);
                    }

                    if (val.StartsWith("$HOME/", StringComparison.Ordinal))
                    {
                        return Path.Combine(linuxHome, val.Substring(6).Replace('/', '\\'));
                    }

                    if (val == "$HOME")
                    {
                        return linuxHome;
                    }

                    if (val.StartsWith("/", StringComparison.Ordinal))
                    {
                        return ToWineZPath(val);
                    }
                }
            }
            catch (Exception)
            {
            }

            return null;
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
