using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using QuantumUpdater.Services;

namespace QuantumUpdater;

/// <summary>
/// Writes crash details to a local log file. Writes the time, the place, the error type,
/// the HResult and the stack trace only. Never writes exception messages, because they can hold user data.
/// </summary>
internal static class CrashLog
{
    private const string FolderName = "QuantumUpdater";
    private const string LogFileName = "winui-crash.log";
    private const string OldLogFileName = "winui-crash.old.log";
    private const long MaxLogBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Writes one entry to the app folder under %LOCALAPPDATA%. Never throws.</summary>
    public static void Write(string where, Exception? ex)
    {
        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                return;
            }

            Write(Path.Combine(localAppData, FolderName), where, ex);
        }
        catch
        {
            // Logging must never crash the app.
        }
    }

    /// <summary>
    /// Writes one entry to the given folder. Does nothing when the folder or the log is a junction, symlink,
    /// hard link (link count over 1), or resolves outside the expected folder. Never throws.
    /// </summary>
    internal static void Write(string folder, string where, Exception? ex)
    {
        lock (Gate)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder) || HasReparsePointAncestor(folder))
                {
                    return;
                }

                Directory.CreateDirectory(folder);

                string? verifiedFolder = VerifyFolder(folder);
                if (verifiedFolder is null)
                {
                    return;
                }

                string logPath = Path.Combine(folder, LogFileName);
                string oldLogPath = Path.Combine(folder, OldLogFileName);
                string? existing = ReadExistingOrRotate(logPath, oldLogPath, verifiedFolder);
                if (existing is null)
                {
                    return;
                }

                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                SafeLocalFile.TryWriteText(folder, LogFileName, existing + Format(where, ex, userProfile));
            }
            catch
            {
                // Logging must never crash the app.
            }
        }
    }

    private static readonly object Gate = new();

    /// <summary>Builds the text of one entry. The user profile path is replaced with %USERPROFILE%.</summary>
    internal static string Format(string where, Exception? ex, string userProfile)
    {
        string now = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
        var text = new StringBuilder();
        text.AppendLine($"{now} [{SafeLabel(where)}]");
        AppendDetails(text, string.Empty, ex, userProfile);
        if (ex?.InnerException is not null)
        {
            AppendDetails(text, "Inner ", ex.InnerException, userProfile);
        }

        text.AppendLine();
        return text.ToString();
    }

    /// <summary>
    /// Replaces the user profile path, in any letter case, with %USERPROFILE%.
    /// F22: any other X:\Users\name folder (another account, a moved profile, a Debug build path) loses its name too.
    /// </summary>
    internal static string Redact(string text, string userProfile)
    {
        if (!string.IsNullOrEmpty(userProfile))
        {
            text = text.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }

        return UsersFolder.Replace(text, "${root}%USERNAME%");
    }

    /// <summary>F22: labels are fixed text from the code, but a diagnostic label can carry an environment value. Keep it short and plain.</summary>
    internal static string SafeLabel(string where)
    {
        var label = new StringBuilder(Math.Min(where.Length, MaxLabelLength));
        foreach (char c in where)
        {
            if (label.Length == MaxLabelLength)
            {
                break;
            }

            label.Append(char.IsAsciiLetterOrDigit(c) || c is ' ' or ':' or '_' or '.' or ',' or '-' ? c : '?');
        }

        return label.ToString();
    }

    private const int MaxLabelLength = 80;

    // A drive, then Users, then one folder name. %USERNAME% is skipped so a second pass changes nothing.
    private static readonly Regex UsersFolder = new(
        @"(?<root>\b[A-Za-z]:[\\/]Users[\\/])(?!%USERNAME%)[^\\/\r\n:*?""<>|]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static void AppendDetails(StringBuilder text, string prefix, Exception? ex, string userProfile)
    {
        text.AppendLine($"{prefix}Type: {ex?.GetType().FullName ?? "(none)"}");
        text.AppendLine($"{prefix}HResult: 0x{(ex?.HResult ?? 0):X8}");
        text.AppendLine($"{prefix}Stack:");
        text.AppendLine(Redact(ex?.StackTrace ?? "(none)", userProfile));
    }

    private static bool HasReparsePointAncestor(string folder)
    {
        string? current = Path.GetFullPath(folder);
        string? root = Path.GetPathRoot(current);
        while (!string.IsNullOrEmpty(current) && !string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
        {
            if (Path.Exists(current) && SafeLocalFile.IsReparsePoint(current))
            {
                return true;
            }

            current = Path.GetDirectoryName(current);
        }

        return false;
    }

    private static string? VerifyFolder(string folder)
    {
        string expected = NormalizeExpectedFolder(folder);
        if (!OperatingSystem.IsWindows())
        {
            return SafeLocalFile.IsReparsePoint(folder) ? null : expected;
        }

        using var handle = CreateFile(
            folder,
            FileReadAttributes,
            FileShareAll,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics | FileFlagOpenReparsePoint,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }

        if (!GetFileInformationByHandle(handle, out var info)
            || (info.FileAttributes & FileAttributeDirectory) == 0
            || (info.FileAttributes & FileAttributeReparsePoint) != 0)
        {
            return null;
        }

        string? finalPath = FinalPath(handle);
        if (finalPath is null)
        {
            return null;
        }

        finalPath = Path.TrimEndingDirectorySeparator(finalPath);
        return string.Equals(finalPath, expected, StringComparison.OrdinalIgnoreCase)
            ? finalPath
            : null;
    }

    private static string? ReadExistingOrRotate(string logPath, string oldLogPath, string verifiedFolder)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (SafeLocalFile.IsReparsePoint(logPath))
            {
                return null;
            }

            if (File.Exists(logPath) && new FileInfo(logPath).Length > MaxLogBytes)
            {
                if (SafeLocalFile.IsReparsePoint(oldLogPath))
                {
                    return null;
                }

                File.Move(logPath, oldLogPath, overwrite: true);
                return string.Empty;
            }

            if (!File.Exists(logPath))
            {
                return string.Empty;
            }

            return SafeLocalFile.TryReadText(verifiedFolder, LogFileName, MaxLogBytes * 2);
        }

        string expectedLog = Path.Combine(verifiedFolder, LogFileName);
        using (var logHandle = CreateFile(
            logPath,
            GenericRead,
            FileShareRead,
            IntPtr.Zero,
            OpenExisting,
            FileFlagOpenReparsePoint,
            IntPtr.Zero))
        {
            if (logHandle.IsInvalid)
            {
                return Marshal.GetLastWin32Error() == ErrorFileNotFound ? string.Empty : null;
            }

            if (!TryValidateExistingFile(logHandle, expectedLog, out long length))
            {
                return null;
            }

            if (length <= MaxLogBytes)
            {
                return ReadAllUtf8(logHandle, length);
            }
        }

        // Over 1 MB: verify oldLogPath (if it exists) before moving the log aside.
        string expectedOldLog = Path.Combine(verifiedFolder, OldLogFileName);
        using (var oldHandle = CreateFile(
            oldLogPath,
            FileReadAttributes,
            FileShareAll,
            IntPtr.Zero,
            OpenExisting,
            FileFlagOpenReparsePoint,
            IntPtr.Zero))
        {
            if (oldHandle.IsInvalid)
            {
                if (Marshal.GetLastWin32Error() != ErrorFileNotFound)
                {
                    return null;
                }
            }
            else if (!TryValidateExistingFile(oldHandle, expectedOldLog, out _))
            {
                return null;
            }
        }

        File.Move(logPath, oldLogPath, overwrite: true);
        return string.Empty;
    }

    private static bool TryValidateExistingFile(SafeFileHandle handle, string expectedFinalPath, out long length)
    {
        length = 0;
        if (!GetFileInformationByHandle(handle, out var info))
        {
            return false;
        }

        if ((info.FileAttributes & (FileAttributeReparsePoint | FileAttributeDirectory)) != 0)
        {
            return false;
        }

        // W19: refuse files with more than one link so writes/rotations never touch hard-linked targets.
        if (info.NumberOfLinks > 1)
        {
            return false;
        }

        string? finalPath = FinalPath(handle);
        if (finalPath is null || !string.Equals(finalPath, expectedFinalPath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        length = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
        return length >= 0;
    }

    private static string? ReadAllUtf8(SafeFileHandle handle, long length)
    {
        if (length == 0)
        {
            return string.Empty;
        }

        if (length > MaxLogBytes)
        {
            return null;
        }

        var bytes = new byte[(int)length];
        int offset = 0;
        while (offset < bytes.Length)
        {
            int read = RandomAccess.Read(handle, bytes.AsSpan(offset), offset);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }

        return Utf8NoBom.GetString(bytes, 0, offset).TrimStart('\uFEFF');
    }

    private static string NormalizeExpectedFolder(string folder)
    {
        string full = Path.GetFullPath(folder);
        if (OperatingSystem.IsWindows())
        {
            var buffer = new char[1024];
            uint len = GetLongPathName(full, buffer, (uint)buffer.Length);
            if (len > 0 && len < buffer.Length)
            {
                full = new string(buffer, 0, (int)len);
            }
        }

        return Path.TrimEndingDirectorySeparator(full);
    }

    private static string? FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[1024];
        uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            return null;
        }

        string path = new(buffer, 0, (int)length);
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path.Substring(8);
        }

        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path.Substring(4);
        }

        return path;
    }

    private const uint GenericRead = 0x80000000;
    private const uint FileReadAttributes = 0x80;
    private const uint FileShareRead = 0x1;
    private const uint FileShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileAttributeDirectory = 0x10;
    private const uint FileAttributeReparsePoint = 0x400;
    private const int ErrorFileNotFound = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public FileTime CreationTime;
        public FileTime LastAccessTime;
        public FileTime LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle file,
        out ByHandleFileInformation fileInformation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandle(
        SafeFileHandle file,
        char[] path,
        uint pathLength,
        uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetLongPathNameW")]
    private static extern uint GetLongPathName(
        string shortPath,
        char[] longPath,
        uint bufferLength);
}
