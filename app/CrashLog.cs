using System.Text.RegularExpressions;

namespace WinZap;

/// <summary>Errors the app survived, or did not, in crash.log in the data
/// folder: what to send when something goes wrong.</summary>
internal static class CrashLog
{
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private static readonly object WriteLock = new();

    public static string FilePath => Path.Combine(App.DataDir, "crash.log");

    public static void Write(string where, Exception error)
    {
        string underneath = Underneath();
        Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {where}{Environment.NewLine}{error}{Environment.NewLine}{underneath}{Environment.NewLine}");
    }

    public static void WriteMessage(string where, string detail)
    {
        Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {where}: {detail}{Environment.NewLine}");
    }

    // A message's file is called after its chat's number and as whoever sent it
    // called it, and Windows puts it in what it says went wrong.
    private static readonly Regex AnyPath = new(
        @"(?:file:///[A-Za-z]:/|(?<![A-Za-z0-9_])[A-Za-z]:[\\/]|\\\\[^\\\r\n""]+\\)[^\r\n""<>|*]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex WhatsAppId = new(
        @"\b\d{5,}(?:[.:_-]\d+)*@(?:s\.whatsapp\.net|lid|g\.us|c\.us|broadcast)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What is said without the names of the user's files or WhatsApp ids:
    /// the kind is left, and where in WinZap's own folder it is.</summary>
    private static string Nameless(string entry)
    {
        string withoutPaths = AnyPath.Replace(entry, found =>
        {
            // Trim trailing sentence punctuation or closing delimiters without
            // stopping early on apostrophes inside filenames (e.g. "Bob's.pdf").
            string raw = found.Value;
            int tail = raw.Length;
            while (tail > 0 && raw[tail - 1] is '\'' or ')' or ']' or '}' or ',' or ';' or ' ')
            {
                tail--;
            }
            string path = raw[..tail];
            string suffix = raw[tail..];
            int code = path.IndexOf(".cs:line ", StringComparison.Ordinal);
            if (code > 0)
            {
                int sep = path.LastIndexOfAny(['\\', '/'], code);
                return path[(sep + 1)..] + suffix;
            }
            string normalized = path.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)
                ? path[8..].Replace('/', '\\')
                : path.Replace('/', '\\');
            string kind = "";
            try
            {
                kind = Path.GetExtension(normalized.TrimEnd('.'));
            }
            catch (ArgumentException)
            {
            }
            kind = kind.Length <= 12 ? kind : "";
            if (!normalized.StartsWith(App.DataDir + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return "…" + kind + suffix;
            }
            string inside = normalized[(App.DataDir.Length + 1)..];
            int folder = inside.IndexOf('\\');
            return (folder < 0 || inside.StartsWith("speech\\", StringComparison.OrdinalIgnoreCase)
                ? inside
                : $"{inside[..folder]}\\…{kind}") + suffix;
        });
        return WhatsAppId.Replace(withoutPaths, match =>
        {
            int at = match.Value.IndexOf('@');
            return "…" + match.Value[at..];
        });
    }

    private static void Append(string entry)
    {
        entry = Nameless(entry);
        lock (WriteLock)
        {
            try
            {
                Directory.CreateDirectory(App.DataDir);
                string path = FilePath;
                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    File.Move(path, path + ".1", overwrite: true);
                }
                File.AppendAllText(path, entry);
            }
            catch (Exception)
            {
                // Nowhere to write it.
            }
        }
    }

    // --- what went wrong underneath, while the window is made ---------------------
    //
    // WinUI reports a window whose XAML can't be made as "XAML parsing
    // failed" and nothing more: the error that caused it (a type that
    // couldn't be made, a file that wasn't there) is thrown and caught
    // inside, and lost. While the window is made, every exception thrown is
    // noted, so crash.log says what it really was.

    private static readonly Queue<string> _seen = new();
    private static bool _watching;

    public static void WatchStart()
    {
        if (_watching)
        {
            return;
        }
        _watching = true;
        AppDomain.CurrentDomain.FirstChanceException += Noted;
    }

    /// <summary>The window is up: nothing more to note.</summary>
    public static void EndStart()
    {
        _watching = false;
        AppDomain.CurrentDomain.FirstChanceException -= Noted;
        lock (_seen)
        {
            _seen.Clear();
        }
    }

    private static void Noted(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
    {
        try
        {
            string seen = $"  {args.Exception.GetType().FullName}: {args.Exception.Message}{Environment.NewLine}"
                + string.Join(Environment.NewLine, (args.Exception.StackTrace ?? "").Split('\n').Take(8).Select(line => "    " + line.Trim()));
            if (args.Exception.InnerException is Exception inner)
            {
                seen += $"{Environment.NewLine}    inner: {inner.GetType().FullName}: {inner.Message}";
            }
            lock (_seen)
            {
                _seen.Enqueue(seen);
                while (_seen.Count > 12)
                {
                    _seen.Dequeue();
                }
            }
        }
        catch (Exception)
        {
            // Noting must never be what fails.
        }
    }

    private static string Underneath()
    {
        lock (_seen)
        {
            return _seen.Count == 0
                ? ""
                : $"Thrown while the window was made (last {_seen.Count}):{Environment.NewLine}{string.Join(Environment.NewLine, _seen)}{Environment.NewLine}";
        }
    }
}
