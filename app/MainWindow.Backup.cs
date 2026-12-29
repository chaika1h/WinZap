using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace WinZap;

/// <summary>
/// Portable password-protected archive backup and restore (.wzbak): lets the
/// user export a password-encrypted snapshot of their SQLite chat archive and
/// merge-restore it after a Windows reinstall or on a new PC.
/// </summary>
public sealed partial class MainWindow
{
    private bool _backupBusy;

    private async Task ExportArchiveBackupAsync()
    {
        if (_backupBusy)
        {
            return;
        }
        if (AppLockOn && !await CheckPasswordAsync(Strings.T("Back up with a password")))
        {
            return;
        }
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"WinZap-backup-{DateTime.Now:yyyy-MM-dd}",
        };
        picker.FileTypeChoices.Add(Strings.T("WinZap backup"), new List<string> { ".wzbak" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }
        // Windows' window stays open when WinZap locks itself behind it.
        if (_locked)
        {
            Ui.DropEmpty(file.Path);
            return;
        }

        string? password = await AskBackupPasswordAsync(Strings.T("Export archive backup"), Strings.T("Export"),
            Strings.T("You'll need this password to restore the backup."), confirm: true);
        if (string.IsNullOrEmpty(password))
        {
            Ui.DropEmpty(file.Path);
            return;
        }

        SetBackupBusy(true);
        Engine.ExportBackup(file.Path, password);
    }

    private async Task ImportArchiveBackupAsync()
    {
        if (_backupBusy)
        {
            return;
        }
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".wzbak");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is null || _locked)
        {
            return;
        }

        string? password = await AskBackupPasswordAsync(Strings.T("Restore archive backup"), Strings.T("Restore"),
            Strings.T("The messages in it are added to the chats you have."), confirm: false);
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        SetBackupBusy(true);
        Engine.ImportBackup(file.Path, password);
    }

    /// <param name="confirm">A new password, typed twice.</param>
    private async Task<string?> AskBackupPasswordAsync(string title, string button, string says, bool confirm)
    {
        var pass = new PasswordBox
        {
            Header = Strings.T("Backup password"),
            PlaceholderText = Strings.T("Enter a strong password"),
        };
        var again = new PasswordBox
        {
            Header = Strings.T("Confirm password"),
            PlaceholderText = Strings.T("Re-enter password"),
            Visibility = confirm ? Visibility.Visible : Visibility.Collapsed,
        };
        var error = new TextBlock
        {
            Foreground = Res<Brush>("SystemFillColorCriticalBrush"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new TextBlock
        {
            Text = says,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        body.Children.Add(pass);
        if (confirm)
        {
            body.Children.Add(again);
        }
        body.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = title,
            Content = body,
            PrimaryButtonText = button,
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };

        void Validate()
        {
            string p = pass.Password;
            if (confirm)
            {
                if (p.Length > 0 && p.Length < 10)
                {
                    error.Text = Strings.T("Use at least 10 characters.");
                    error.Visibility = Visibility.Visible;
                    dialog.IsPrimaryButtonEnabled = false;
                }
                else if (again.Password.Length > 0 && p != again.Password)
                {
                    error.Text = Strings.T("Passwords do not match.");
                    error.Visibility = Visibility.Visible;
                    dialog.IsPrimaryButtonEnabled = false;
                }
                else
                {
                    error.Visibility = Visibility.Collapsed;
                    dialog.IsPrimaryButtonEnabled = p.Length >= 10 && p == again.Password;
                }
            }
            else
            {
                error.Visibility = Visibility.Collapsed;
                dialog.IsPrimaryButtonEnabled = p.Length > 0;
            }
        }

        pass.PasswordChanged += (_, _) => Validate();
        again.PasswordChanged += (_, _) => Validate();

        if (await HeadedDialog.AskAsync(dialog) != ContentDialogResult.Primary)
        {
            return null;
        }
        return pass.Password;
    }

    private void SetBackupBusy(bool busy)
    {
        _backupBusy = busy;
        SettingsChanged();
    }

    private void BackupResultArrived(JsonElement json)
    {
        string action = json.TryGetProperty("action", out JsonElement actEl) ? actEl.GetString() ?? "" : "";
        bool ok = json.TryGetProperty("ok", out JsonElement okEl) && okEl.GetBoolean();
        if (action == "auto")
        {
            List<string>? kept = json.TryGetProperty("kept", out JsonElement keptEl) ? keptEl.EnumerateArray().Select(one => one.GetString() ?? "").ToList() : null;
            AutoBackupMade(ok ? kept ?? new List<string>() : null, ok ? "" : Text(json, "error"));
            return;
        }
        SetBackupBusy(false);
        long messages = json.TryGetProperty("messages", out JsonElement msgEl) ? msgEl.GetInt64() : 0;
        long chats = json.TryGetProperty("chats", out JsonElement chatEl) ? chatEl.GetInt64() : 0;
        string err = json.TryGetProperty("error", out JsonElement errEl) ? errEl.GetString() ?? "" : "";

        if (!ok)
        {
            Toast(err.Length > 0 ? Strings.Said(err) : Strings.T("Backup operation failed."), ToastKind.Error);
            return;
        }
        if (action == "export")
        {
            Toast(Strings.F($"Backup saved ({messages:N0} messages across {chats:N0} chats)."), ToastKind.Success);
        }
        else if (action == "import")
        {
            if (messages == 0 && chats == 0)
            {
                Toast(Strings.T("Archive is already up to date — no new messages to restore."), ToastKind.Info);
            }
            else
            {
                Toast(Strings.F($"Restored {messages:N0} messages across {chats:N0} chats."), ToastKind.Success);
            }
            if (_open is not null)
            {
                Engine.GetMessages(_open.Id, 60);
            }
        }
    }
}
