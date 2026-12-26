using System.Diagnostics;

namespace WinZap;

/// <summary>
/// Integrates WinZap with Windows Explorer's "Send to" menu via a standard
/// shortcut in <c>%APPDATA%\Microsoft\Windows\SendTo\WinZap.lnk</c> (no MSIX
/// package required) and passes selected files to an already-running WinZap
/// instance via a short-lived handoff file.
/// </summary>
internal static class SendTo
{
    private const int MaxFilesPerBatch = 100;

    public static string ShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.SendTo),
        "WinZap.lnk");

    private static string HandoffFile => Path.Combine(App.DataDir, "sendto-handoff.txt");

    /// <summary>Whether the "Send to -> WinZap" shortcut currently exists.</summary>
    public static bool Exists => File.Exists(ShortcutPath);

    /// <summary>Creates or removes the Explorer "Send to -> WinZap" shortcut.
    /// Uses environment variables for paths so no shell quoting or injection is possible.</summary>
    public static bool SetEnabled(bool enabled, string? exePath = null)
    {
        try
        {
            string link = ShortcutPath;
            if (!enabled)
            {
                if (File.Exists(link))
                {
                    File.Delete(link);
                }
                return true;
            }
            string? exe = exePath ?? Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            {
                return false;
            }
            string? folder = Path.GetDirectoryName(link);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }
            var psi = new ProcessStartInfo
            {
                // By its whole path: a bare name is looked for in the current folder first.
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-WindowStyle");
            psi.ArgumentList.Add("Hidden");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(
                "$ws = New-Object -ComObject WScript.Shell; " +
                "$sc = $ws.CreateShortcut($env:WZ_LNK); " +
                "$sc.TargetPath = $env:WZ_EXE; " +
                "$sc.WorkingDirectory = Split-Path -Parent $env:WZ_EXE; " +
                "$sc.IconLocation = ($env:WZ_EXE + ',0'); " +
                "$sc.Description = 'Send files via WinZap'; " +
                "$sc.Save()");
            psi.Environment["WZ_LNK"] = link;
            psi.Environment["WZ_EXE"] = exe;
            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }
            proc.WaitForExit(10_000);
            return proc.ExitCode == 0 && File.Exists(link);
        }
        catch (Exception error)
        {
            CrashLog.Write("updating Explorer SendTo shortcut", error);
            return false;
        }
    }

    /// <summary>Extracts existing local file paths passed on the command line (ignoring
    /// switches like --tray, WhatsApp URIs, and directories).</summary>
    public static string[] FindFiles(IEnumerable<string> args)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in args)
        {
            string trimmed = raw.Trim().Trim('"');
            if (trimmed.Length == 0
                || string.Equals(trimmed, Startup.TrayArg, StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("whatsapp:", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            try
            {
                if (File.Exists(trimmed))
                {
                    string full = Path.GetFullPath(trimmed);
                    if (seen.Add(full))
                    {
                        found.Add(full);
                        if (found.Count >= MaxFilesPerBatch)
                        {
                            break;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Ignore malformed argument strings.
            }
        }
        return found.ToArray();
    }

    /// <summary>Hands Explorer-selected files from a second instance to the running one.</summary>
    public static void HandOff(string[] files)
    {
        if (files.Length == 0)
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(App.DataDir);
            string tmp = HandoffFile + ".new";
            File.WriteAllLines(tmp, files);
            File.Move(tmp, HandoffFile, overwrite: true);
        }
        catch (Exception error)
        {
            CrashLog.Write("writing SendTo handoff", error);
        }
    }

    /// <summary>Takes the handed-over file list once if fresh (&lt; 30 s old).</summary>
    public static string[]? TakeHandoff()
    {
        try
        {
            var info = new FileInfo(HandoffFile);
            if (!info.Exists)
            {
                return null;
            }
            string[] lines = File.ReadAllLines(info.FullName);
            bool fresh = DateTime.UtcNow - info.LastWriteTimeUtc < TimeSpan.FromSeconds(30);
            info.Delete();
            if (!fresh)
            {
                return null;
            }
            string[] valid = FindFiles(lines);
            return valid.Length > 0 ? valid : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
