using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace WinZap;

/// <summary>
/// The backup WinZap makes by itself every week, into a folder that was
/// chosen for it and under a password that was given once: when it is due it
/// waits for the PC to be left alone, though not for ever.
/// </summary>
public sealed partial class MainWindow
{
    private const long BackupEvery = 7 * 24 * 3600;
    /// <summary>Due for so long, it is made while the PC is used too.</summary>
    private const long BackupPatience = 24 * 3600;
    private static readonly TimeSpan LeftAlone = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan BackupLook = TimeSpan.FromMinutes(5), BackupAgain = TimeSpan.FromHours(1);

    private DispatcherTimer? _backupTimer;
    private DateTime _backupNotBefore;
    /// <summary>It is being made because something of it was just set: how it
    /// went is said.</summary>
    private bool _backupAwaited;
    /// <summary>Its folder or password is being asked for. One begun meanwhile
    /// would be made as it was before, and count as the one for what is set.</summary>
    private bool _backupBeingSet;
    /// <summary>One that failed was told of, once for each time WinZap is open.</summary>
    private bool _backupFailTold;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size, Tick;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInput last);

    /// <summary>How long nobody has touched the keyboard or the mouse, in
    /// WinZap or elsewhere.</summary>
    private static TimeSpan Untouched()
    {
        var last = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref last) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - last.Tick)) : TimeSpan.Zero;
    }

    /// <summary>Its clock runs only while there is something to wait for.</summary>
    private void SyncAutoBackup()
    {
        if (!_settings.AutoBackup)
        {
            _backupTimer?.Stop();
            return;
        }
        if (_backupTimer is null)
        {
            _backupTimer = new DispatcherTimer();
            _backupTimer.Tick += (_, _) => _ = LookAtBackupAsync();
        }
        long due = _settings.LastBackupAt + BackupEvery - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // Not in one go: the PC sleeps, and its clock is set.
        _backupTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(due, BackupLook.TotalSeconds, 6 * 3600));
        _backupTimer.Start();
    }

    private async Task LookAtBackupAsync()
    {
        long late = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - _settings.LastBackupAt - BackupEvery;
        bool now = late >= 0 && DateTime.UtcNow >= _backupNotBefore && (late > BackupPatience || Untouched() >= LeftAlone);
        if (now && BackupCan())
        {
            await MakeAutoBackupAsync();
        }
        SyncAutoBackup();
    }

    /// <summary>Not while the history is still coming in, which it would be
    /// half of, nor in a call.</summary>
    private bool BackupCan() =>
        _settings.AutoBackup && !_backupBusy && !_backupBeingSet && !_quitting && !_warming && _syncHigh < 0 && _callWindow is not { Ended: false };

    private async Task MakeAutoBackupAsync()
    {
        string folder = _settings.BackupFolder;
        SetBackupBusy(true);
        // Of a drive or a PC that is away this may take its time.
        bool there = await Task.Run(() => Directory.Exists(folder));
        if (!_settings.AutoBackup)
        {
            _backupAwaited = false;
            SetBackupBusy(false);
            return;
        }
        if (!there)
        {
            AutoBackupMade(null, "The backup folder isn't there.");
            return;
        }
        string name = $"WinZap {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.wzbak";
        Engine.ExportBackup(Path.Combine(folder, name), _settings.BackupPassword, _settings.BackupsMade);
    }

    /// <param name="kept">Those that are there now; null when it wasn't made.</param>
    /// <param name="problem">Why it wasn't, in English as the engine says it.</param>
    private void AutoBackupMade(List<string>? kept, string problem)
    {
        SetBackupBusy(false);
        bool awaited = _backupAwaited;
        _backupAwaited = false;
        // Turned off, or logged out, while it was made.
        if (!_settings.AutoBackup)
        {
            return;
        }
        if (kept is not null)
        {
            _settings.BackupsMade = kept;
            _settings.LastBackupAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _backupFailTold = false;
        }
        else
        {
            _backupNotBefore = DateTime.UtcNow + BackupAgain;
        }
        _settings.BackupProblem = problem;
        _settings.Save();
        SyncAutoBackup();
        SettingsChanged();
        if (awaited)
        {
            Toast(problem.Length > 0 ? Strings.Said(problem) : Strings.T("Backup saved."), problem.Length > 0 ? ToastKind.Error : ToastKind.Success);
        }
        else
        {
            TellBackupProblem();
        }
    }

    /// <summary>One made by itself is missed by nobody: that it wasn't is said
    /// where it is seen, now or as the window comes back.</summary>
    private void TellBackupProblem()
    {
        if (_backupFailTold || _settings.BackupProblem.Length == 0 || !_settings.AutoBackup || !_windowActive || _locked)
        {
            return;
        }
        _backupFailTold = true;
        Toast(Strings.T("The weekly backup couldn't be made."), ToastKind.Error, Strings.T("Open settings"), () => OpenSettings(SettingsIndex.Storage, "backupauto"));
    }

    // --- in Settings ------------------------------------------------------------

    /// <summary>The switch, and once it is on where the backups go and their
    /// password.</summary>
    private FrameworkElement[] AutoBackupRows(SettingsPage page)
    {
        async void Turn(bool on)
        {
            if (on)
            {
                await SetAutoBackupAsync(folder: true, password: true);
            }
            else
            {
                StopAutoBackup();
            }
            page.Ask();
        }
        Button folder = SettingsPage.Word(Strings.T("Change…"), () => _ = SetAutoBackupAsync(folder: true));
        Button password = SettingsPage.Word(Strings.T("Change…"), () => _ = SetAutoBackupAsync(password: true));
        page.Follow(() => folder.IsEnabled = password.IsEnabled = !_backupBusy);
        return
        [
            page.Switch("backupauto", () => _settings.AutoBackup, Turn, able: () => _settings.AutoBackup || !_backupBusy, under: () =>
                !_settings.AutoBackup ? Strings.T("The last three are kept.")
                : _settings.BackupProblem.Length > 0 ? Strings.Said(_settings.BackupProblem)
                : _settings.LastBackupAt > 0 ? Strings.F($"Last backup: {LastBackupDay()}") : ""),
            page.Only("backupauto", () => _settings.AutoBackup,
                page.Row("backupfolder", folder, under: () => _settings.BackupFolder).View,
                page.Row("backuppassword", password).View),
        ];
    }

    private string LastBackupDay() =>
        DateTimeOffset.FromUnixTimeSeconds(_settings.LastBackupAt).LocalDateTime.ToString(Strings.Dates("d MMMM yyyy"));

    /// <summary>Asks where the backups go and for their password, or for one of
    /// the two, and makes one so at once. With the app lock on it asks for the
    /// PIN first: whoever has both can read every chat elsewhere.</summary>
    private async Task SetAutoBackupAsync(bool folder = false, bool password = false)
    {
        if (_backupBusy || _backupBeingSet)
        {
            return;
        }
        (string where, string under) = (_settings.BackupFolder, _settings.BackupPassword);
        _backupBeingSet = true;
        bool still;
        try
        {
            if (AppLockOn && !await CheckPasswordAsync(Strings.T("Back up every week")))
            {
                return;
            }
            if (folder)
            {
                where = await PickBackupFolderAsync() ?? "";
            }
            if (where.Length > 0 && password)
            {
                under = await AskAutoBackupPasswordAsync() ?? "";
            }
            still = _backupBeingSet;
        }
        finally
        {
            _backupBeingSet = false;
        }
        // Not for one who was logged out meanwhile.
        if (still && where.Length > 0 && under.Length > 0)
        {
            (_settings.AutoBackup, _settings.BackupFolder, _settings.BackupPassword) = (true, where, under);
            BackUpNow();
        }
    }

    /// <summary>One at once, so that what was just set is seen to work.</summary>
    private void BackUpNow()
    {
        (_settings.LastBackupAt, _settings.BackupProblem) = (0, "");
        _settings.Save();
        _backupNotBefore = default;
        if (BackupCan())
        {
            _backupAwaited = true;
            _ = MakeAutoBackupAsync();
        }
        SyncAutoBackup();
        SettingsChanged();
    }

    private Task<string?> AskAutoBackupPasswordAsync() => AskBackupPasswordAsync(Strings.T("Backup password"), Strings.T("Save"),
        Strings.T("Write it down. WinZap remembers it on this PC only, and without it no backup can be opened."), confirm: true);

    private async Task<string?> PickBackupFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFolder? folder = await picker.PickSingleFolderAsync();
        // WinZap locked itself behind Windows' window, which stays open.
        return folder?.Path is { Length: > 0 } path && !_locked ? path : null;
    }

    /// <summary>No more of them; those there are stay.</summary>
    private void StopAutoBackup()
    {
        (_settings.AutoBackup, _settings.BackupPassword, _settings.BackupProblem) = (false, "", "");
        _settings.Save();
        SyncAutoBackup();
    }

    /// <summary>The next to be linked here is not to have this one's backups
    /// deleted for theirs, nor made under this password.</summary>
    private void ClearAutoBackupOnLogout()
    {
        _backupBeingSet = false;
        _settings.BackupsMade.Clear();
        (_settings.BackupFolder, _settings.LastBackupAt) = ("", 0);
        StopAutoBackup();
    }
}
