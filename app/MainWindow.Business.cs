using System.Text.Json;
using Windows.ApplicationModel.DataTransfer;

namespace WinZap;

/// <summary>
/// A business's buttons pressed (BusinessButtons): a quick reply, or a
/// list's row, answered as WhatsApp answers it (the engine sends it,
/// quoting the message); a link opened; a number called (Windows' phone
/// app, if any); a code copied; a product asked about. And what was in an
/// order, and the pictures on a shop's cards, as they come.
/// </summary>
public sealed partial class MainWindow
{
    private void BusinessButtonPressed(MessageItem message, BusinessButton button, uint? card)
    {
        string value = button.Value;
        switch (button.Kind)
        {
            case "reply":
                Engine.PressButton(message.Chat, message.Id, button.Id, button.Text, button.Index, card);
                GoToLatest();
                break;
            case "ask":
                StartReply(message);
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

    /// <summary>A picture on a shop's card, in the viewer.</summary>
    private void OpenShopPicture(ShopPicture picture)
    {
        MessageItem message = picture.Message;
        string name = _open?.Name ?? "";
        OpenViewer(
            [
                new ViewerItem
                {
                    Chat = message.Chat,
                    // No id: what the viewer does to a message (goes to it,
                    // stars it) is for one that is the photo.
                    Kind = picture.Kind,
                    Title = message.SenderName.Length > 0 ? message.SenderName : name,
                    SenderId = message.SenderId.Length > 0 ? message.SenderId : message.Chat,
                    Time = Format.When(message.Ts),
                    Path = picture.Path,
                    Ts = message.Ts,
                },
            ],
            0);
    }

    /// <summary>"order", "order_picture" and "order_failed".</summary>
    private void OrderEvent(string type, JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "", id = json.GetProperty("id").GetString() ?? "";
        List<OrderLine>? lines = type == "order" ? BusinessParts.Lines(json) : null;
        foreach (MessageItem message in AllChatMessages().Where(item => item.Chat == chat && item.Id == id).Concat(ThreadCopies(chat, id)))
        {
            switch (type)
            {
                case "order":
                    message.OrderCame(lines, BusinessParts.Sum(json, "total"));
                    break;
                case "order_picture":
                    message.OrderPictureCame(json.GetProperty("line").GetInt32(), json.GetProperty("picture").GetString() ?? "");
                    break;
                default:
                    message.OrderCame(null, null, json.GetProperty("why").GetString() ?? "failed");
                    break;
            }
        }
    }
}
