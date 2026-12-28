using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The window's side of the PDF reader (<see cref="PdfReader"/>): which files
/// go to it, and what it asks of the window it lies over.
/// </summary>
public sealed partial class MainWindow : IPdfHost
{
    /// <summary>Made with the first PDF opened.</summary>
    private PdfReader? _pdfReader;

    private bool PdfOpen => _pdfReader is { IsOpen: true };

    /// <summary>A document opened: a PDF here, anything else in its own app.</summary>
    private void OpenDocumentFile(string path, MessageItem? message)
    {
        // Its download ended with WinZap locked: not over the lock.
        if (_locked)
        {
            _whenUnlocked = () => OpenDocumentFile(path, message);
            return;
        }
        if (PdfReader.IsPdf(path))
        {
            _pdfReader ??= new PdfReader(this);
            _pdfReader.Open(path, message);
        }
        else
        {
            _ = OpenFile(path);
        }
    }

    Grid IPdfHost.Root => Root;

    ChatItem? IPdfHost.OpenChat => _open;

    ImageSource? IPdfHost.MyPicture => _meAvatar.ProfilePicture;

    string IPdfHost.MyId => _me;

    bool IPdfHost.Locked => _locked;

    void IPdfHost.GoToMessage(MessageItem message)
    {
        // To the chat, not back to the Media window: that goes.
        DropMediaWindow();
        GoToMessage(message);
    }

    void IPdfHost.Forward(MessageItem message) => _ = ForwardAsync(message);

    void IPdfHost.SaveAs(MessageItem message, string path) => _ = SaveMediaAsAsync(message, path);

    void IPdfHost.OpenElsewhere(string path) => _ = OpenFile(path);

    void IPdfHost.CoverChanged(int fadeMs) => SyncMicaOverlayBackdrop(fadeMs);

    bool IPdfHost.HideMediaWindow()
    {
        if (_mediaWindow is not { IsOpen: true })
        {
            return false;
        }
        // Kept as it is, to come back when the PDF is closed.
        _mwAway = true;
        _mediaWindow.Hide();
        return true;
    }

    void IPdfHost.ReturnToMediaWindow() => ReturnToMediaWindow();

    void IPdfHost.FocusComposer() => ScheduleComposerFocusRestore();
}
