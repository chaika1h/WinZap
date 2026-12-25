using Windows.ApplicationModel.DataTransfer;

namespace WinZap;

/// <summary>
/// A business's buttons pressed (BusinessButtons): a quick reply, or a
/// list's row, answered as WhatsApp answers it (the engine sends it,
/// quoting the message); a link opened; a number called (Windows' phone
/// app, if any); a code copied.
/// </summary>
public sealed partial class MainWindow
{
    private void BusinessButtonPressed(MessageItem message, string kind, string id, string text, string value, uint index)
    {
        switch (kind)
        {
            case "reply":
                Engine.PressButton(message.Chat, message.Id, id, text, index);
                GoToLatest();
                break;
            case "url":
                // A WhatsApp link opens in WinZap; any other in the browser.
                if (WhatsAppLinks.Parse(value) is { Kind: not "web" })
                {
                    OpenLinkWhenReady(value);
                }
                else if (Uri.TryCreate(value.Contains("://", StringComparison.Ordinal) ? value : "https://" + value, UriKind.Absolute, out Uri? link))
                {
                    ExternalLinks.Open(link);
                }
                break;
            case "call":
                if (value.Length > 0 && Uri.TryCreate("tel:" + new string(value.Where(c => char.IsAsciiDigit(c) || c == '+').ToArray()), UriKind.Absolute, out Uri? call))
                {
                    ExternalLinks.Open(call);
                }
                break;
            case "copy":
                if (value.Length > 0)
                {
                    var package = new DataPackage();
                    package.SetText(value);
                    Clipboard.SetContent(package);
                    Toast(Strings.T("Copied"), ToastKind.Success);
                }
                break;
        }
    }
}
