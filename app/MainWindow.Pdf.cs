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
        // To the chat, not back to the Media window under it: that goes.
        DropMediaWindow();
        GoToMessage(message);
    }

    void IPdfHost.Forward(MessageItem message) => _ = ForwardAsync(message);

    Task<bool> IPdfHost.SaveAs(MessageItem message, string path) => SaveMediaAsAsync(message, path, shown: true);

    void IPdfHost.Reply(MessageItem message)
    {
        DropMediaWindow();
        StartReply(message);
    }

    Flyout IPdfHost.Reactions(Func<MessageItem?> message) =>
        ReactFlyout(() => message() is { } one && CanReact(one) ? one : null);

    void IPdfHost.OpenElsewhere(string path) => _ = OpenFile(path);

    void IPdfHost.CoverChanged(int fadeMs) => SyncMicaOverlayBackdrop(fadeMs);

    bool IPdfHost.FromMediaWindow => MediaWindowOpen;

    void IPdfHost.FocusBehind() => FocusBehind();
}
