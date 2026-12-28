using System.Text.Json;

namespace WinZap;

/// <summary>
/// The viewer opened from a chat goes back through all the chat's photos
/// and videos, as WhatsApp's does, not only those the chat has shown: they
/// are asked of the archive as it opens, a page at a time, and join the
/// filmstrip in their place; more come as the filmstrip nears its start.
/// Those without a bubble here show without the actions that need one.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The tab name the archive's answer comes back with.</summary>
    private const string ViewerHistoryTab = "viewer";
    private const int ViewerHistoryPage = 200;

    private string? _viewerHistoryChat;
    private string _viewerHistoryName = "";
    private bool _viewerHistoryMore;
    private bool _viewerHistoryAsking;

    private void AskViewerHistory(string chat, string chatName)
    {
        _viewerHistoryChat = chat;
        _viewerHistoryName = chatName;
        _viewerHistoryMore = true;
        _viewerHistoryAsking = true;
        Engine.GetChatMedia(chat, ViewerHistoryTab, null, ViewerHistoryPage);
    }

    /// <summary>The filmstrip near its start: the page before, if there is one.</summary>
    private void AskOlderViewerHistory()
    {
        if (_viewerHistoryChat is not string chat || !_viewerHistoryMore || _viewerHistoryAsking || _viewerItems.Count == 0)
        {
            return;
        }
        _viewerHistoryAsking = true;
        ViewerItem oldest = _viewerItems.MinBy(item => item.Ts)!;
        Engine.GetChatMedia(chat, ViewerHistoryTab, (oldest.Ts, oldest.Id), ViewerHistoryPage);
    }

    private void StopViewerHistory()
    {
        _viewerHistoryChat = null;
        _viewerHistoryAsking = false;
    }

    /// <summary>A page of the chat's photos and videos: those not in the
    /// filmstrip yet put in their place, the one showing kept.</summary>
    private void ViewerHistoryArrived(string chat, JsonElement json)
    {
        if (!_viewerOpen || chat != _viewerHistoryChat)
        {
            return;
        }
        _viewerHistoryAsking = false;
        _viewerHistoryMore = json.GetProperty("more").GetBoolean();
        var known = new HashSet<string>(_viewerItems.Select(item => item.Id));
        var gifIds = new HashSet<string>(
            Messages.Where(message => message.Chat == chat && message.IsGif).Select(message => message.Id),
            StringComparer.Ordinal);
        var added = new List<ViewerItem>();
        foreach (JsonElement item in json.GetProperty("items").EnumerateArray())
        {
            string id = item.GetProperty("id").GetString() ?? "";
            string kind = item.GetProperty("kind").GetString() ?? "image";
            bool isGif = (item.TryGetProperty("gif", out JsonElement gif) && gif.ValueKind == JsonValueKind.True)
                || gifIds.Contains(id);
            if (id.Length == 0 || isGif || !known.Add(id) || kind is not ("image" or "video"))
            {
                continue;
            }
            string path = item.GetProperty("media_path").GetString() ?? "";
            bool fromMe = item.GetProperty("from_me").GetBoolean();
            string sender = Strings.Us(item.GetProperty("sender_name").GetString() ?? "");
            string rawSender = item.GetProperty("sender").GetString() ?? "";
            added.Add(new ViewerItem
            {
                Chat = chat,
                Id = id,
                Kind = kind,
                Title = fromMe ? Strings.T("You") : sender.Length > 0 ? sender : _viewerHistoryName,
                SenderId = fromMe ? "" : rawSender.Length > 0 ? rawSender : chat,
                Time = Format.When(item.GetProperty("ts").GetInt64()),
                Caption = item.GetProperty("caption").GetString() ?? "",
                Width = item.GetProperty("width").GetInt32(),
                Height = item.GetProperty("height").GetInt32(),
                Path = path,
                Ts = item.GetProperty("ts").GetInt64(),
                Duration = item.GetProperty("duration").GetInt32(),
                Thumb = item.GetProperty("thumb").GetString() ?? "",
                FileSize = FileSizeOf(item),
            });
        }
        if (added.Count == 0)
        {
            SettleFilmstrip();
            return;
        }
        ViewerItem showing = _viewerItems[_viewerIndex];
        int was = _viewerIndex;
        _viewerItems = _viewerItems.Concat(added).OrderBy(item => item.Ts).ToList();
        _viewerIndex = _viewerItems.IndexOf(showing);
        FilmstripGrew(before: _viewerIndex - was);
        UpdateViewerArrows();
    }
}
