namespace WinZap;

/// <summary>
/// Files WinZap made only to send them (a recording, a photo made smaller, a
/// cut video, a downloaded GIF) that are still there: what was sent is kept
/// with the archive, and this is one more copy of it, never looked at again.
/// The bubbles of a running WinZap may still show theirs, so those of an
/// earlier day are cleared away, once, a while after it starts.
/// </summary>
internal static class Leftovers
{
    private static readonly string[] InTemp =
    [
        "WinZap voice *.wav", "WinZap seg *.wav", "WinZap preview *.wav", "WinZap level *.wav",
        "WinZap camera.jpg", "WinZap profile picture.jpg", "WinZap group icon *.jpg",
    ];

    public static async Task ClearAsync()
    {
        // Not while it starts, when everything else reads from the disk.
        await Task.Delay(TimeSpan.FromSeconds(40)).ConfigureAwait(false);
        DateTime before = DateTime.UtcNow.AddDays(-1);
        Clear(App.Outbox, "*", before);
        foreach (string made in InTemp)
        {
            Clear(Path.GetTempPath(), made, before);
        }
    }

    private static void Clear(string folder, string name, DateTime before)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return;
            }
            foreach (string path in Directory.EnumerateFiles(folder, name))
            {
                // A copied file has the date of what it was copied from.
                if (File.GetLastWriteTimeUtc(path) < before && File.GetCreationTimeUtc(path) < before)
                {
                    Ui.TryDelete(path);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CrashLog.Write("clearing files made to be sent", error);
        }
    }
}
