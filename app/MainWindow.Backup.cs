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
    private Button? _backupExportBtn;
    private Button? _backupImportBtn;

    private async Task ExportArchiveBackupAsync()
    {
        if (_backupBusy)
        {
            return;
        }
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"WinZap-backup-{DateTime.Now:yyyy-MM-dd}",
        };
        picker.FileTypeChoices.Add(Strings.T("WinZap backup"), [".wzbak"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        string? password = await AskBackupPasswordAsync(confirm: true);
        if (string.IsNullOrEmpty(password))
        {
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
        if (file is null)
        {
            return;
        }

        string? password = await AskBackupPasswordAsync(confirm: false);
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        SetBackupBusy(true);
        Engine.ImportBackup(file.Path, password);
    }

    private async Task<string?> AskBackupPasswordAsync(bool confirm)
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
            Text = confirm
                ? Strings.T("Choose a password to encrypt this backup. You will need it to restore your messages on another PC or after reinstalling Windows.")
                : Strings.T("Enter the password used when this backup was created. Restored messages will be merged with your existing chats."),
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
            Title = confirm ? Strings.T("Export archive backup") : Strings.T("Restore archive backup"),
            Content = body,
            PrimaryButtonText = confirm ? Strings.T("Export") : Strings.T("Restore"),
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

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return null;
        }
        return pass.Password;
    }

    private void SetBackupBusy(bool busy)
    {
        _backupBusy = busy;
        if (_backupExportBtn is not null)
        {
            _backupExportBtn.IsEnabled = !busy;
        }
        if (_backupImportBtn is not null)
        {
            _backupImportBtn.IsEnabled = !busy;
        }
    }

    private void BackupResultArrived(JsonElement json)
    {
        SetBackupBusy(false);
        string action = json.TryGetProperty("action", out JsonElement actEl) ? actEl.GetString() ?? "" : "";
        bool ok = json.TryGetProperty("ok", out JsonElement okEl) && okEl.GetBoolean();
        long messages = json.TryGetProperty("messages", out JsonElement msgEl) ? msgEl.GetInt64() : 0;
        long chats = json.TryGetProperty("chats", out JsonElement chatEl) ? chatEl.GetInt64() : 0;
        string err = json.TryGetProperty("error", out JsonElement errEl) ? errEl.GetString() ?? "" : "";

        if (!ok)
        {
            Toast(err.Length > 0 ? Strings.Engine(err) : Strings.T("Backup operation failed."), ToastKind.Error);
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
