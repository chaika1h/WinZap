using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A WhatsApp link opened in WinZap (WhatsAppLinks.cs), as WhatsApp opens
/// it: a number's chat, with the message the link starts it with; a chat
/// to pick for a message to share; a group's invite, to see and join. What
/// needs the server waits for the connection.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A link that waits for WinZap to be connected.</summary>
    private WhatsAppLink? _linkWaiting;
    private bool _online;
    /// <summary>The message a link's chat starts with, once it opens.</summary>
    private string? _linkText;
    /// <summary>The invite the open "Join group" question is about.</summary>
    private string? _inviteAsked;
    /// <summary>The private id whose chat was asked of the engine.</summary>
    private string? _resolveAsked;

    /// <summary>The "chat_resolved" event: the chat a person's private id
    /// is known by here (their number's), opened.</summary>
    private void ChatResolvedArrived(JsonElement json)
    {
        string asked = json.GetProperty("asked").GetString() ?? "";
        if (asked != _resolveAsked)
        {
            return;
        }
        _resolveAsked = null;
        string id = json.GetProperty("id").GetString() ?? asked;
        ChatItem? known = _allChats.FirstOrDefault(chat => chat.Id == id);
        OpenChatById(id, known?.Name ?? "");
    }

    /// <summary>A link WinZap was started with, or handed by a second WinZap.</summary>
    public void OpenLinkWhenReady(string text)
    {
        if (WhatsAppLinks.Parse(text) is not WhatsAppLink link)
        {
            return;
        }
        // Just started by it: the chats (and their names) come first. Locked,
        // the password does.
        if (_allChats.Count == 0 || _locked)
        {
            _linkWaiting = link;
            return;
        }
        if (link.Kind == "newchat")
        {
            ShowNewChat(NewChatButton);
            return;
        }
        // A chat named by its id (here, a group, or a person's private id,
        // which the engine turns into their number): at once, connected or not.
        if (link.Kind == "open" && (!link.Code.EndsWith("@s.whatsapp.net", StringComparison.Ordinal)
            || _allChats.Any(chat => chat.Id == link.Code)))
        {
            OpenLink(link);
            return;
        }
        // A chat already here opens at once, connected or not.
        if (link.Kind == "chat" && _allChats.Any(chat => chat.Id == link.Phone + "@s.whatsapp.net"))
        {
            OpenLink(link);
            return;
        }
        if (!_online)
        {
            _linkWaiting = link;
            return;
        }
        OpenLink(link);
    }

    /// <summary>Connected: the link that waited for it opens.</summary>
    private void LinkOnline(bool online)
    {
        _online = online;
        if (online)
        {
            RetryWaitingLink();
            foreach (NumberAsk ask in _numberAsks.ToArray())
            {
                ask.Again();
            }
        }
    }

    /// <summary>The chats came: a link that waited for them opens (or
    /// waits on for the connection, if it needs it).</summary>
    private void LinkChatsLoaded()
    {
        if (_allChats.Count > 0)
        {
            RetryWaitingLink();
            RetryWaitingSendFiles();
            RetryPendingReminderJump();
        }
    }

    private void RetryWaitingLink()
    {
        if (_linkWaiting is WhatsAppLink link)
        {
            _linkWaiting = null;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => OpenLinkWhenReady(link.Raw));
        }
    }

    /// <summary>Whether a link clicked in WinZap is one it opens itself.</summary>
    private bool OpensInWinZap(Uri uri) => WhatsAppLinks.Parse(uri.OriginalString) is { Kind: not "web" };

    private void OpenLink(WhatsAppLink link)
    {
        switch (link.Kind)
        {
            case "chat":
            {
                string id = link.Phone + "@s.whatsapp.net";
                if (_allChats.FirstOrDefault(chat => chat.Id == id) is ChatItem known)
                {
                    OpenChatById(known.Id, known.Name);
                    StartWith(link.Text);
                    return;
                }
                // Not a chat here yet: whether the number is on WhatsApp first.
                _linkText = link.Text;
                _numberAsked = "+" + link.Phone;
                Engine.CheckNumber("+" + link.Phone);
                return;
            }
            case "share":
                _ = ShareLinkTextAsync(link.Text);
                return;
            case "open":
                // A person's number not yet a chat here: checked first.
                if (_allChats.FirstOrDefault(chat => chat.Id == link.Code) is ChatItem chat)
                {
                    OpenChatById(chat.Id, chat.Name);
                }
                else if (link.Code.EndsWith("@lid", StringComparison.Ordinal))
                {
                    // A person by their private id: the engine knows their number.
                    _resolveAsked = link.Code;
                    Engine.ResolveChat(link.Code);
                }
                else if (link.Code.EndsWith("@s.whatsapp.net", StringComparison.Ordinal))
                {
                    OpenLink(link with { Kind = "chat", Phone = link.Code.Split('@')[0] });
                }
                else
                {
                    OpenChatById(link.Code);
                }
                return;
            case "invite":
                _inviteAsked = link.Code;
                Engine.InviteInfo(link.Code);
                return;
            default:
                // A channel or a business's link: WhatsApp's page in the browser.
                if (Uri.TryCreate(link.Raw, UriKind.Absolute, out Uri? uri) && ExternalLinks.CanOpen(uri))
                {
                    ExternalLinks.Open(uri);
                }
                else
                {
                    Toast(Strings.T("WinZap can't open this kind of WhatsApp link yet."), ToastKind.Info);
                }
                return;
        }
    }

    /// <summary>The chat the link opened starts with its message, ready to
    /// send (as WhatsApp puts it in the message box).</summary>
    private void StartWith(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        Composer.Text = text;
        Composer.SelectionStart = text.Length;
        Composer.Focus(FocusState.Programmatic);
    }

    /// <summary>The number's chat opened after the check: its message too.</summary>
    private void LinkChatOpened()
    {
        string? text = _linkText;
        _linkText = null;
        StartWith(text);
    }

    /// <summary>Logged out: pending link and invite lookups belong to the previous account.</summary>
    private void ClearPendingLinksOnLogout()
    {
        _linkWaiting = null;
        _linkText = null;
        _inviteAsked = null;
        _resolveAsked = null;
    }

    /// <summary>A message to share, with no number: a chat is picked for it.</summary>
    private async Task ShareLinkTextAsync(string text)
    {
        await HeadedDialog.NoneOpenAsync();
        if (_locked)
        {
            _whenUnlocked = () => _ = ShareLinkTextAsync(text);
            return;
        }
        if (await PickChatAsync(Strings.T("Send message"), Format.OneLine(text)) is PersonRow chosen)
        {
            OpenChatById(chosen.Id, chosen.Name);
            StartWith(text);
        }
    }

    /// <summary>The "invite_info" event: what the invite leads to.</summary>
    private void InviteInfoArrived(JsonElement json)
    {
        string code = json.GetProperty("code").GetString() ?? "";
        if (code != _inviteAsked)
        {
            return;
        }
        _inviteAsked = null;
        string error = json.GetProperty("error").GetString() ?? "";
        if (error.Length > 0)
        {
            Toast(Strings.T(error), ToastKind.Error);
            return;
        }
        string id = json.GetProperty("id").GetString() ?? "";
        string name = json.GetProperty("name").GetString() ?? "";
        if (json.GetProperty("member").GetBoolean())
        {
            if (_locked)
            {
                _whenUnlocked = () => OpenChatById(id, name);
                return;
            }
            // In it already: its chat, as WhatsApp does.
            OpenChatById(id, name);
            return;
        }
        uint size = json.GetProperty("size").GetUInt32();
        string description = json.GetProperty("description").GetString() ?? "";
        if (_locked)
        {
            _whenUnlocked = () => _ = AskJoinAsync(code, id, name, size, description);
            return;
        }
        _ = AskJoinAsync(code, id, name, size, description);
    }

    /// <summary>As WhatsApp asks: the group's picture, name, size and
    /// description, and Join.</summary>
    private async Task AskJoinAsync(string code, string id, string name, uint size, string description)
    {
        await HeadedDialog.NoneOpenAsync();
        if (_locked)
        {
            _whenUnlocked = () => _ = AskJoinAsync(code, id, name, size, description);
            return;
        }
        var body = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        PersonPicture picture = Picture(id, name, true, 88);
        picture.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(picture);
        body.Children.Add(new TextBlock
        {
            Text = name,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Style = Res<Style>("SubtitleTextBlockStyle"),
        });
        body.Children.Add(new TextBlock
        {
            Text = size > 0 ? Strings.F($"Group · {size} members") : Strings.T("Group"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        });
        if (description.Trim().Length > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = description.Trim(),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 6,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 8, 0, 0),
                IsTextSelectionEnabled = true,
            });
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Content = body,
            PrimaryButtonText = Strings.T("Join group"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            Engine.JoinGroup(code);
        }
    }

    /// <summary>The "group_joined" event: its chat opens (or, waiting for
    /// an admin, a word that the request went).</summary>
    private void GroupJoinedArrived(JsonElement json)
    {
        string id = json.GetProperty("id").GetString() ?? "";
        if (json.GetProperty("pending").GetBoolean())
        {
            Toast(Strings.T("Your request to join was sent to the group's admins."), ToastKind.Info);
            return;
        }
        OpenChatById(id);
    }
}
