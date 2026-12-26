namespace WinZap;

/// <summary>Starting with Windows: the per-user Run key, as installers set it.</summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string TrayArg = "--tray";

    private static string BuildCommand(string path, bool startInTray) =>
        startInTray ? $"\"{path}\" {TrayArg}" : $"\"{path}\"";

    private static string ExtractExePath(string command)
    {
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed[1..end] : trimmed.Trim('"');
        }
        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    /// <summary>Switched off on Windows' Startup apps page: its own
    /// record of the entry starts with an odd byte (3) when off.</summary>
    public static bool BlockedByWindows
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
            return key?.GetValue("WinZap") is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
        }
    }

    /// <summary>An entry left by WinZap run from elsewhere points to the
    /// installed WinZap once there is one, or to this one when the old
    /// program is gone; a copy run from the dist folder doesn't take it.</summary>
    public static void FollowMove(bool startInTray = false)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue("WinZap") is not string old || Environment.ProcessPath is not string path)
            {
                return;
            }
            string oldPath = ExtractExePath(old);
            string targetPath = !string.Equals(oldPath, path, StringComparison.OrdinalIgnoreCase)
                && (Installed(path) || !File.Exists(oldPath))
                ? path
                : oldPath;
            string wanted = BuildCommand(targetPath, startInTray);
            if (!string.Equals(old, wanted, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue("WinZap", wanted);
            }
        }
        catch (Exception)
        {
            // The registry refused: the old entry stays.
        }
    }

    private static bool Installed(string path) => path.StartsWith(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WinZap") + Path.DirectorySeparatorChar,
        StringComparison.OrdinalIgnoreCase);

    public static bool Enabled
    {
        get
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("WinZap") is string;
        }
        set => SetEnabled(value, startInTray: false);
    }

    public static void SetEnabled(bool enabled, bool startInTray)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled && Environment.ProcessPath is string path)
            {
                key.SetValue("WinZap", BuildCommand(path, startInTray));
            }
            else
            {
                key.DeleteValue("WinZap", throwOnMissingValue: false);
            }
        }
        catch (Exception)
        {
            // The registry refused.
        }
    }

    /// <summary>Updates the --tray argument on the existing Run entry without enabling startup if it is off.</summary>
    public static void SyncTrayFlag(bool startInTray)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue("WinZap") is string old)
            {
                string exe = ExtractExePath(old);
                if (exe.Length > 0)
                {
                    key.SetValue("WinZap", BuildCommand(exe, startInTray));
                }
            }
        }
        catch (Exception)
        {
            // The registry refused.
        }
    }
}
