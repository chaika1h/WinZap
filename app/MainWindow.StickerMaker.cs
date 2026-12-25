using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>
/// The window's side of the sticker maker (<see cref="StickerMaker"/>): it
/// is opened from the picker and the attach menu, and sends to the open chat.
/// </summary>
public sealed partial class MainWindow : IStickerMakerHost
{
    private StickerMaker? _stickerMaker;

    private Task OpenStickerMakerAsync(StickerPickerKind kind = StickerPickerKind.All) =>
        (_stickerMaker ??= new StickerMaker(this)).OpenAsync(kind);

    private Task OpenStickerMakerFromClipboardAsync() =>
        (_stickerMaker ??= new StickerMaker(this)).OpenFromClipboardAsync();

    nint IStickerMakerHost.Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    XamlRoot IStickerMakerHost.XamlRoot => Content.XamlRoot;

    ChatItem? IStickerMakerHost.OpenChat => _open;

    string? IStickerMakerHost.TakeReply(ChatItem chat)
    {
        string? reply = _open?.Id == chat.Id ? ReplyId() : null;
        if (reply is not null)
        {
            CancelReply();
        }
        return reply;
    }

    void IStickerMakerHost.Toast(string text, ToastKind kind) => Toast(text, kind);
}
