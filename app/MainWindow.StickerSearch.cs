using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>
/// Sticker search past the user's own, as WhatsApp's: WhatsApp's sticker
/// store (its own packs, on its public sticker server, each sticker tagged
/// with emoji: found by the emoji a word names, or by its pack's name) and
/// GIPHY's GIFs, then its stickers (with the key the GIF tab uses), as
/// WhatsApp's own search lists them. They follow the user's own matching
/// stickers in the grid; one of WhatsApp's is sent as it is, one of GIPHY's
/// is made a WhatsApp sticker by the engine first (centred on the square,
/// cut to fit WhatsApp's size limit).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The "chat" a found sticker's tile stands for: none of the user's.</summary>
    private const string StoreStickers = "wa-store";
    private const string GiphyStickers = "giphy";
    private const string StickerServer = "https://static.whatsapp.net/sticker";
    /// <summary>The store's list, kept a day: WhatsApp changes its packs seldom.</summary>
    private static readonly TimeSpan StoreKept = TimeSpan.FromDays(1);

    /// <summary>One of WhatsApp's stickers: its pack, the emoji it is tagged
    /// with, its preview on the sticker server, and where its file is on
    /// WhatsApp's media servers (the hashes and key in base64).</summary>
    private sealed record StoreSticker(
        string Pack, string PackName, bool Animated, int Index, string[] Emojis, string Preview,
        string Url, string DirectPath, string MediaKey, string FileHash, string EncFileHash,
        long FileSize, int Width, int Height);

    private List<StoreSticker>? _store;
    private Task? _storeLoading;
    private string _storeLanguage = "";
    private DateTimeOffset _storeLoadedAt;
    /// <summary>What a found sticker's tile sends, by (chat, id).</summary>
    private readonly Dictionary<(string, string), Action> _webStickerSends = new();
    /// <summary>The found stickers for <see cref="_webQuery"/>, once both searches answered.</summary>
    private List<StickerItem> _webStickers = new();
    private string _webQuery = "";
    private int _webGeneration;
    private bool _webSearching;
    private DispatcherTimer? _webSearchTimer;

    private static string StoreCache => Path.Combine(App.DataDir, "sticker-store.json");

    private static bool IsWebSticker(StickerItem sticker) => sticker.Chat is StoreStickers or GiphyStickers;

    /// <summary>The words searched changed (from FillStickers): the web is
    /// asked once typing pauses, GIPHY counting each search against the key.</summary>
    private void WebStickersFor(string query)
    {
        if (query == _webQuery)
        {
            return;
        }
        _webQuery = query;
        _webStickers = new List<StickerItem>();
        _webGeneration++;
        _webSearching = query.Length > 0;
        _webSearchTimer?.Stop();
        if (query.Length == 0)
        {
            _webStickerSends.Clear();
            return;
        }
        if (_webSearchTimer is null)
        {
            _webSearchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _webSearchTimer.Tick += (_, _) =>
            {
                _webSearchTimer.Stop();
                _ = SearchWebStickersAsync(_webQuery, _webGeneration);
            };
        }
        _webSearchTimer.Start();
    }

    private async Task SearchWebStickersAsync(string query, int generation)
    {
        var found = new List<(StickerItem Item, Action Send)>();
        // GIPHY's GIFs, then its stickers, as WhatsApp lists them: asked side
        // by side, either shown when the other fails.
        bool giphy = _settings.GiphyKey.Length > 0;
        Task<List<(StickerItem Item, Action Send)>> gifs = giphy
            ? GiphyAsync("gifs", GiphyGifsShown, query)
            : Task.FromResult(new List<(StickerItem, Action)>());
        Task<List<(StickerItem Item, Action Send)>> stickers = giphy
            ? GiphyAsync("stickers", GiphyStickersShown, query)
            : Task.FromResult(new List<(StickerItem, Action)>());
        try
        {
            if (_storeLoading is null
                || (_storeLoading.IsCompleted && (_storeLanguage != Strings.WithoutCountry || DateTimeOffset.UtcNow - _storeLoadedAt >= StoreKept)))
            {
                _storeLoading = LoadStickerStoreAsync();
            }
            await _storeLoading;
        }
        catch (Exception)
        {
            // Not reached: the other half is shown all the same.
        }
        if (generation != _webGeneration)
        {
            return;
        }
        found.AddRange(StoreMatches(query).Select(StoreItem));
        foreach (Task<List<(StickerItem Item, Action Send)>> part in new[] { gifs, stickers })
        {
            try
            {
                found.AddRange(await part);
            }
            catch (Exception)
            {
                // GIPHY not reached, or the key refused: the rest alone.
            }
        }
        if (generation != _webGeneration)
        {
            return;
        }
        _webStickerSends.Clear();
        var items = new List<StickerItem>(found.Count);
        foreach ((StickerItem item, Action send) in found)
        {
            _webStickerSends[(item.Chat, item.Id)] = send;
            items.Add(item);
        }
        _webStickers = items;
        _webSearching = false;
        if (_panelOpen && _panelTab == 2)
        {
            FillStickers();
        }
    }

    // --- WhatsApp's sticker store ------------------------------------------------------

    /// <summary>The store's stickers: from the copy kept today, else from
    /// the sticker server (the list of packs, then each pack's stickers),
    /// in the language in use. An old copy serves when the server can't be
    /// reached.</summary>
    private async Task LoadStickerStoreAsync()
    {
        string language = Strings.WithoutCountry;
        string? stale = null;
        try
        {
            if (File.Exists(StoreCache))
            {
                stale = await File.ReadAllTextAsync(StoreCache);
                using JsonDocument kept = JsonDocument.Parse(stale);
                long fetched = kept.RootElement.GetProperty("fetched").GetInt64();
                DateTimeOffset fetchedAt = DateTimeOffset.FromUnixTimeSeconds(fetched);
                if (kept.RootElement.GetProperty("language").GetString() == language
                    && DateTimeOffset.UtcNow - fetchedAt < StoreKept)
                {
                    _store = ReadStore(kept.RootElement.GetProperty("stickers"));
                    _storeLanguage = language;
                    _storeLoadedAt = fetchedAt;
                    return;
                }
            }
        }
        catch (Exception)
        {
            stale = null;
        }
        string region = System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName;
        try
        {
            JsonArray stickers = await Task.Run(() => FetchStoreAsync(language, region));
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var cache = new JsonObject
            {
                ["fetched"] = now.ToUnixTimeSeconds(),
                ["language"] = language,
                ["stickers"] = stickers,
            };
            string text = cache.ToJsonString();
            using JsonDocument fresh = JsonDocument.Parse(text);
            _store = ReadStore(fresh.RootElement.GetProperty("stickers"));
            _storeLanguage = language;
            _storeLoadedAt = now;
            Directory.CreateDirectory(App.DataDir);
            await File.WriteAllTextAsync(StoreCache, text);
        }
        catch (Exception)
        {
            if (stale is not null)
            {
                try
                {
                    using JsonDocument kept = JsonDocument.Parse(stale);
                    _store = ReadStore(kept.RootElement.GetProperty("stickers"));
                    _storeLanguage = language;
                    _storeLoadedAt = DateTimeOffset.UtcNow;
                    return;
                }
                catch (Exception)
                {
                    // Corrupt stale cache: allow the next search to retry cleanly.
                }
            }
            // Asked again with the next search.
            _storeLoading = null;
            throw;
        }
    }

    /// <summary>Every sticker of the store's packs (Lottie ones aside, which
    /// aren't pictures), each pack asked for a few at a time.</summary>
    private static async Task<JsonArray> FetchStoreAsync(string language, string region)
    {
        string list = await Web.GetStringAsync(
            $"{StickerServer}?cat=all&lg={Uri.EscapeDataString(language)}&country={Uri.EscapeDataString(region)}&ver=2");
        using JsonDocument packs = JsonDocument.Parse(list);
        var wanted = packs.RootElement.EnumerateArray()
            .Where(pack => !(pack.TryGetProperty("lottie", out JsonElement lottie) && lottie.ValueKind == JsonValueKind.Number && lottie.GetInt32() != 0))
            .Select(pack => (
                Id: Text(pack, "sticker-pack-id"),
                Animated: pack.TryGetProperty("animated", out JsonElement animated) && animated.ValueKind == JsonValueKind.Number && animated.GetInt32() != 0,
                Previews: pack.TryGetProperty("preview-image-ids", out JsonElement previews) && previews.ValueKind == JsonValueKind.Array
                    ? previews.EnumerateArray().Select(preview => preview.GetString() ?? "").ToArray()
                    : Array.Empty<string>()))
            .Where(pack => pack.Id.Length > 0 && pack.Previews.Length > 0)
            .ToList();
        using var gate = new SemaphoreSlim(6);
        JsonArray?[] perPack = await Task.WhenAll(wanted.Select(async pack =>
        {
            await gate.WaitAsync();
            try
            {
                string data = await Web.GetStringAsync(
                    $"{StickerServer}?lottie=0&cat=sticker_pack_data&id={Uri.EscapeDataString(pack.Id)}&lg={Uri.EscapeDataString(language)}");
                using JsonDocument parsed = JsonDocument.Parse(data);
                JsonElement root = parsed.RootElement.ValueKind == JsonValueKind.Array && parsed.RootElement.GetArrayLength() > 0
                    ? parsed.RootElement[0]
                    : parsed.RootElement;
                string name = Text(root, "name");
                var stickers = new JsonArray();
                if (!root.TryGetProperty("stickers", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
                {
                    return stickers;
                }
                int index = 0;
                foreach (JsonElement item in items.EnumerateArray())
                {
                    // The pack's previews are its stickers', in order.
                    if (index < pack.Previews.Length && Text(item, "direct-path").Length > 0 && Text(item, "media-key").Length > 0)
                    {
                        var emojis = new JsonArray();
                        if (item.TryGetProperty("emojis", out JsonElement tags) && tags.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement tag in tags.EnumerateArray())
                            {
                                emojis.Add((JsonNode)JsonValue.Create(tag.GetString() ?? ""));
                            }
                        }
                        stickers.Add((JsonNode)new JsonObject
                        {
                            ["pack"] = pack.Id,
                            ["name"] = name,
                            ["animated"] = pack.Animated,
                            ["index"] = index,
                            ["emojis"] = emojis,
                            ["preview"] = pack.Previews[index],
                            ["url"] = Text(item, "url"),
                            ["direct_path"] = Text(item, "direct-path"),
                            ["media_key"] = Text(item, "media-key"),
                            ["file_hash"] = Text(item, "file-hash"),
                            ["enc_file_hash"] = Text(item, "enc-file-hash"),
                            ["file_size"] = item.TryGetProperty("file-size", out JsonElement size) && size.ValueKind == JsonValueKind.Number ? size.GetInt64() : 0,
                            ["width"] = item.TryGetProperty("width", out JsonElement width) && width.ValueKind == JsonValueKind.Number ? width.GetInt32() : 512,
                            ["height"] = item.TryGetProperty("height", out JsonElement height) && height.ValueKind == JsonValueKind.Number ? height.GetInt32() : 512,
                        });
                    }
                    index++;
                }
                return stickers;
            }
            catch (Exception)
            {
                // One pack not had: the others are.
                return null;
            }
            finally
            {
                gate.Release();
            }
        }));
        var all = new JsonArray();
        foreach (JsonArray? stickers in perPack)
        {
            if (stickers is null)
            {
                continue;
            }
            foreach (JsonNode? sticker in stickers.ToList())
            {
                stickers.Remove(sticker);
                all.Add(sticker);
            }
        }
        if (all.Count == 0)
        {
            throw new InvalidOperationException("The sticker store sent no stickers.");
        }
        return all;
    }

    private static List<StoreSticker> ReadStore(JsonElement stickers) => stickers.EnumerateArray()
        .Select(sticker => new StoreSticker(
            Text(sticker, "pack"),
            Text(sticker, "name"),
            sticker.TryGetProperty("animated", out JsonElement animated) && animated.ValueKind == JsonValueKind.True,
            sticker.GetProperty("index").GetInt32(),
            sticker.GetProperty("emojis").EnumerateArray().Select(emoji => emoji.GetString() ?? "").ToArray(),
            Text(sticker, "preview"),
            Text(sticker, "url"),
            Text(sticker, "direct_path"),
            Text(sticker, "media_key"),
            Text(sticker, "file_hash"),
            Text(sticker, "enc_file_hash"),
            sticker.GetProperty("file_size").GetInt64(),
            sticker.GetProperty("width").GetInt32(),
            sticker.GetProperty("height").GetInt32()))
        .ToList();

    /// <summary>The store's stickers for the words: those tagged with an
    /// emoji they name (the best named first), or an emoji typed, or in a
    /// pack whose name has them.</summary>
    private List<StoreSticker> StoreMatches(string query)
    {
        if (_store is null || query.Length == 0)
        {
            return new List<StoreSticker>();
        }
        static string Bare(string emoji) => emoji.Replace("️", "");
        List<string> named = EmojisNamed(query).Select(Bare).ToList();
        // Emoji typed in the search are looked for as whole grapheme clusters
        // (preserving ZWJ sequences, flags, and skin-tone modifiers).
        var clusters = System.Globalization.StringInfo.GetTextElementEnumerator(query);
        while (clusters.MoveNext())
        {
            string typed = Bare(clusters.GetTextElement());
            if (typed.Length > 0 && (_emojiNames.ContainsKey(typed) || _emojiBase.ContainsKey(typed)))
            {
                named.Insert(0, typed);
            }
        }
        string folded = Fold(query);
        return _store
            .Select(sticker =>
            {
                int rank = named.FindIndex(emoji => sticker.Emojis.Any(tag => Bare(tag) == emoji));
                bool inPack = folded.Length > 1 && Fold(sticker.PackName).Contains(folded, StringComparison.Ordinal);
                return (Sticker: sticker, Rank: rank >= 0 ? rank : inPack ? named.Count : -1);
            })
            .Where(match => match.Rank >= 0)
            .OrderBy(match => match.Rank)
            .Select(match => match.Sticker)
            .Take(60)
            .ToList();
    }

    /// <summary>The emoji whose name or keywords (English, and the language
    /// in use) best match the words: the emoji panel's own search.</summary>
    private List<string> EmojisNamed(string query)
    {
        if (_emojiCodes.Count == 0)
        {
            if (!_suggestAsked)
            {
                _suggestAsked = true;
                Engine.GetEmoji();
            }
            return new List<string>();
        }
        return EmojisFor(query)
            .Select(found => found.Emoji)
            .Take(6)
            .ToList();
    }

    private (StickerItem Item, Action Send) StoreItem(StoreSticker sticker)
    {
        string id = $"{sticker.Pack}/{sticker.Index}";
        var item = new StickerItem(StoreStickers, id, $"{StickerServer}?img={Uri.EscapeDataString(sticker.Preview)}", "", "",
            false, string.Concat(sticker.Emojis), sticker.PackName, false, false, 0, 0);
        return (item, () => SendStoreSticker(sticker));
    }

    private void SendStoreSticker(StoreSticker sticker)
    {
        if (_open is null)
        {
            return;
        }
        Engine.SendStoreSticker(_open.Id, new JsonObject
        {
            ["url"] = sticker.Url,
            ["direct_path"] = sticker.DirectPath,
            ["media_key"] = sticker.MediaKey,
            ["file_sha256"] = sticker.FileHash,
            ["file_enc_sha256"] = sticker.EncFileHash,
            ["file_length"] = sticker.FileSize,
            ["width"] = sticker.Width,
            ["height"] = sticker.Height,
            ["animated"] = sticker.Animated,
        }, ReplyId());
        CancelReply();
        _panel?.Hide();
    }

    // --- GIPHY's GIFs and stickers ---------------------------------------------------

    /// <summary>The largest WebP of a GIF fetched to make a sticker of: past
    /// it, GIPHY's smaller copy (most are far under it).</summary>
    private const long GiphyWebpLimit = 8 * 1024 * 1024;

    /// <summary>How many of GIPHY's GIFs, then stickers, a search shows: about
    /// as many as WhatsApp's.</summary>
    private const int GiphyGifsShown = 20;
    private const int GiphyStickersShown = 40;

    /// <summary>GIPHY's GIFs or stickers (<paramref name="kind"/>: "gifs" or
    /// "stickers") for the words, as WhatsApp's sticker search shows them: a
    /// moving preview each, and its animated WebP to send.</summary>
    private async Task<List<(StickerItem Item, Action Send)>> GiphyAsync(string kind, int limit, string query)
    {
        string key = Uri.EscapeDataString(_settings.GiphyKey);
        string language = Uri.EscapeDataString(Strings.WithoutCountry);
        string text = await Web.GetStringAsync(
            $"https://api.giphy.com/v1/{kind}/search?api_key={key}&limit={limit}&lang={language}&q={Uri.EscapeDataString(query)}");
        using JsonDocument json = JsonDocument.Parse(text);
        var found = new List<(StickerItem, Action)>();
        foreach (JsonElement gif in json.RootElement.GetProperty("data").EnumerateArray())
        {
            if (!gif.TryGetProperty("images", out JsonElement images))
            {
                continue;
            }
            string id = Text(gif, "id");
            string preview = Rendition(images, "fixed_width_small", "url") is { Length: > 0 } small ? small : Rendition(images, "fixed_width", "url");
            string webp = Rendition(images, "original", "webp") is { Length: > 0 } original
                && (!long.TryParse(Rendition(images, "original", "webp_size"), out long size) || size <= GiphyWebpLimit)
                ? original
                : Rendition(images, "fixed_width", "webp");
            if (id.Length == 0 || preview.Length == 0 || webp.Length == 0)
            {
                continue;
            }
            var item = new StickerItem(GiphyStickers, id, preview, "", "", false, "", Text(gif, "title"), false, false, 0, 0);
            found.Add((item, () => _ = SendGiphyStickerAsync(webp)));
        }
        return found;
    }

    private static string Rendition(JsonElement images, string name, string field) =>
        images.TryGetProperty(name, out JsonElement rendition) && rendition.TryGetProperty(field, out JsonElement value)
            ? value.GetString() ?? ""
            : "";

    /// <summary>A GIPHY sticker: its WebP fetched, then made a WhatsApp
    /// sticker and sent by the engine.</summary>
    private async Task SendGiphyStickerAsync(string webp)
    {
        if (_open is null)
        {
            return;
        }
        ChatItem chat = _open;
        string? reply = ReplyId();
        _panel?.Hide();
        Toast(Strings.T("Sending sticker…"), ToastKind.Info);
        try
        {
            Directory.CreateDirectory(App.Outbox);
            string path = Path.Combine(App.Outbox, Guid.NewGuid().ToString("N") + ".webp");
            await File.WriteAllBytesAsync(path, await Web.GetByteArrayAsync(webp));
            Engine.SendWebSticker(chat.Id, path, reply);
            if (reply is not null && _open?.Id == chat.Id && ReplyId() == reply)
            {
                CancelReply();
            }
        }
        catch (Exception error)
        {
            Toast(Strings.F($"The sticker couldn't be sent: {error.Message}"), ToastKind.Error);
        }
    }
}
