using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace WinZap;

/// <summary>
/// Windows notifications for new messages, with a box to reply from the
/// notification. One per chat: a newer message replaces the older one.
/// Each one is checked as posted (Windows gives it an id). One that wasn't
/// (Windows' notification service restarted under a WinZap that sat in
/// the tray, the PC woke from sleep) is posted again after registering
/// afresh. What happened is noted in notifications.log, with no names or
/// words, to tell why one didn't show.
/// </summary>
internal static class Notifier
{
    private const string Group = "chats";
    private static bool _registered;
    private static bool _subscribed;
    private static string _iconPath = "";

    /// <summary>A notification was clicked (action="open"), marked as read
    /// (action="mark_read"), or answered (action="reply" with text); called on a background thread.</summary>
    public static event Action<string, string, string?>? Invoked;

    /// <summary>A chat's notification was dismissed via <see cref="Remove"/>.</summary>
    public static event Action<string>? Removed;

    public static void Register(string iconPath)
    {
        _iconPath = iconPath;
        try
        {
            AppNotificationManager manager = AppNotificationManager.Default;
            // Must be subscribed before registering (once: registering
            // again later mustn't answer a click twice).
            if (!_subscribed)
            {
                manager.NotificationInvoked += (_, args) => Handle(args);
                _subscribed = true;
            }
            manager.Register("WinZap", new Uri(iconPath));
            _registered = true;
        }
        catch (Exception error)
        {
            // Notifications off: Windows refused the registration.
            Note($"not registered: {Describe(error)}");
        }
    }

    /// <summary>Registered afresh, for notifications that stopped being posted.</summary>
    private static void RegisterAgain()
    {
        try
        {
            if (_registered)
            {
                AppNotificationManager.Default.Unregister();
            }
        }
        catch (Exception)
        {
            // Gone already.
        }
        _registered = false;
        if (_iconPath.Length > 0)
        {
            Register(_iconPath);
        }
    }

    /// <summary>When a notification started WinZap, what it asked for.</summary>
    public static void Handle(AppNotificationActivatedEventArgs args)
    {
        if (!args.Arguments.TryGetValue("chat", out string? chat))
        {
            return;
        }
        string action = args.Arguments.TryGetValue("action", out string? act) && !string.IsNullOrEmpty(act)
            ? act
            : "open";
        string? payload = null;
        if (action == "reply"
            && args.UserInput.TryGetValue("reply", out string? text) && text.Trim().Length > 0)
        {
            payload = text.Trim();
        }
        else if (action == "reminder"
            && args.Arguments.TryGetValue("msg", out string? msgId) && !string.IsNullOrEmpty(msgId))
        {
            payload = msgId;
        }
        Invoked?.Invoke(chat, action, payload);
    }

    /// <summary>Notifications come without Windows' sound.</summary>
    public static bool Silent { get; set; }

    private const string Reminders = "reminders";

    /// <summary>What a reminder is called among Windows' notifications.</summary>
    public static string ReminderTag(string chat, string messageId) => Tag($"rem:{chat}:{messageId}");

    /// <summary>Shows a Windows toast notification for a due message reminder.</summary>
    /// <param name="quiet">On Windows' list again, without popping up.</param>
    public static bool ShowReminder(string chat, string messageId, string title, string preview, string avatar = "", bool quiet = false)
    {
        if (!_registered)
        {
            RegisterAgain();
            if (!_registered)
            {
                return false;
            }
        }
        try
        {
            if (AppNotificationManager.Default.Setting != AppNotificationSetting.Enabled)
            {
                return false;
            }
            var builder = new AppNotificationBuilder()
                .AddArgument("action", "reminder")
                .AddArgument("chat", chat)
                .AddArgument("msg", messageId)
                .AddText(title)
                .AddText(preview)
                .AddButton(new AppNotificationButton(Strings.T("Open message"))
                    .AddArgument("action", "reminder")
                    .AddArgument("chat", chat)
                    .AddArgument("msg", messageId));
            SetPicture(builder, avatar);
            AppNotification notification = builder.BuildNotification();
            notification.Tag = ReminderTag(chat, messageId);
            notification.Group = Reminders;
            notification.SuppressDisplay = quiet;
            AppNotificationManager.Default.Show(notification);
            return notification.Id != 0;
        }
        catch (Exception error)
        {
            Note($"reminder not posted: {Describe(error)}");
            return false;
        }
    }

    /// <param name="quiet">Only the one in the notification centre is
    /// brought up to date: nothing pops up (a burst in the same chat).</param>
    /// <returns>Whether Windows took it.</returns>
    /// <param name="quote">A line above the message: what it replies to.</param>
    public static bool Show(string chat, string title, string line, int unread, string avatar, bool silent = false, bool quiet = false, string inlineImage = "", string quote = "", bool hideActions = false)
    {
        if (!_registered)
        {
            RegisterAgain();
            if (!_registered)
            {
                return false;
            }
        }
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                AppNotificationSetting setting = AppNotificationManager.Default.Setting;
                if (setting != AppNotificationSetting.Enabled)
                {
                    // Off in Windows' settings (for WinZap, or all apps): nothing to retry.
                    Note($"not shown: Windows has them {setting}");
                    return false;
                }
                AppNotification notification = Build(chat, title, line, quote, unread, avatar, silent, quiet, inlineImage, hideActions);
                AppNotificationManager.Default.Show(notification);
                if (notification.Id != 0)
                {
                    Note(quiet ? "updated quietly" : "shown");
                    return true;
                }
                Note($"not posted (attempt {attempt}): Windows gave it no id");
            }
            catch (Exception error)
            {
                Note($"not posted (attempt {attempt}): {Describe(error)}");
            }
            if (attempt == 1)
            {
                RegisterAgain();
            }
        }
        return false;
    }

    /// <summary>The chat's picture, round; without one (previews hidden, a
    /// locked chat) WinZap's logo, so the text lines up all the same.</summary>
    private static void SetPicture(AppNotificationBuilder builder, string avatar)
    {
        if (avatar.Length > 0 && File.Exists(avatar))
        {
            builder.SetAppLogoOverride(new Uri(avatar), AppNotificationImageCrop.Circle);
            return;
        }
        string logo = Path.Combine(AppContext.BaseDirectory, "Assets", "WinZap-256.png");
        if (File.Exists(logo))
        {
            builder.SetAppLogoOverride(new Uri(logo), AppNotificationImageCrop.Default);
        }
    }

    /// <summary>With its picture shown, a photo's or video's line doesn't say
    /// what it is before its caption ("📷 Photo" said again over the picture),
    /// as the chat's quotes and reply bar don't: "Ali: look at this", not
    /// "Ali: 📷 Photo look at this". With no caption, the word stays, without
    /// its emoji ("Ali: Photo").</summary>
    internal static string WithoutPictureLabel(string line)
    {
        (string Emoji, string Label)[] labels =
        [
            ("\U0001F3A5", Strings.T("Video message")),
            ("\U0001F4F7", Strings.T("Photo")),
            ("\U0001F3A5", Strings.T("Video")),
            ("\U0001F3A5", Strings.T("GIF")),
        ];
        foreach ((string emoji, string label) in labels)
        {
            string token = $"{emoji} {label}";
            int at = line.IndexOf(token, StringComparison.Ordinal);
            // Where the message's words start: the line's start, or after "Ali: ".
            if (at < 0 || (at > 0 && !line[..at].EndsWith(": ", StringComparison.Ordinal)))
            {
                continue;
            }
            string rest = line[(at + token.Length)..];
            if (rest.Length > 0 && !char.IsWhiteSpace(rest[0]))
            {
                // Another word that only starts like it ("Videos…").
                continue;
            }
            rest = rest.TrimStart();
            return line[..at] + (rest.Length > 0 ? rest : label);
        }
        return line;
    }

    private static AppNotification Build(string chat, string title, string line, string quote, int unread, string avatar, bool silent, bool quiet, string inlineImage, bool hideActions)
    {
        if (inlineImage.Length > 0 && File.Exists(inlineImage))
        {
            line = WithoutPictureLabel(line);
        }
        var builder = new AppNotificationBuilder()
            .AddArgument("action", "open")
            .AddArgument("chat", chat)
            .AddText(title);
        if (quote.Length > 0)
        {
            builder.AddText(quote);
        }
        builder.AddText(line);
        if (!hideActions)
        {
            builder
                .AddTextBox("reply", Strings.T("Type a reply"), "")
                .AddButton(new AppNotificationButton(Strings.T("Send"))
                    .AddArgument("action", "reply")
                    .AddArgument("chat", chat)
                    .SetInputId("reply"))
                .AddButton(new AppNotificationButton(Strings.T("Mark as read"))
                    .AddArgument("action", "mark_read")
                    .AddArgument("chat", chat));
            if (unread > 1)
            {
                builder.SetAttributionText(Strings.F($"{unread} unread messages"));
            }
        }
        if (Silent || silent)
        {
            builder.MuteAudio();
        }
        SetPicture(builder, avatar);
        if (inlineImage.Length > 0 && File.Exists(inlineImage))
        {
            builder.SetInlineImage(new Uri(inlineImage));
        }
        AppNotification notification = builder.BuildNotification();
        notification.Tag = Tag(chat);
        notification.Group = Group;
        notification.SuppressDisplay = quiet;
        return notification;
    }

    /// <summary>Produces a crisp, toast-safe inline image file for a downloaded
    /// photo, video frame, or sticker (never blowing up low-res blur thumbnails):
    /// photos and video frames keep their aspect ratio downscaled to at most 720 px;
    /// stickers are rendered at natural size centered on a transparent PNG canvas.</summary>
    public static async Task<string> PrepareInlineImageAsync(
        string chat,
        string id,
        string kind,
        string sourcePath,
        string thumbPath = "")
    {
        if (string.IsNullOrEmpty(sourcePath) && string.IsNullOrEmpty(thumbPath))
        {
            return "";
        }
        try
        {
            bool isSticker = kind == "sticker";
            bool isVideoNote = kind == "ptv";
            bool isVideo = kind is "video" or "gif";
            bool isImage = kind == "image";
            if (!isSticker && !isVideoNote && !isVideo && !isImage)
            {
                return "";
            }
            string inputPath = isSticker && thumbPath.Length > 0 && File.Exists(thumbPath)
                ? thumbPath
                : isVideoNote && (sourcePath.Length == 0 || !File.Exists(sourcePath)) && thumbPath.Length > 0
                    ? thumbPath
                    : sourcePath;
            if (inputPath.Length == 0 || !File.Exists(inputPath))
            {
                return "";
            }

            string dir = Path.Combine(App.DataDir, "notify-thumbs");
            Directory.CreateDirectory(dir);
            string hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes($"{chat}:{id}")))[..16];
            string suffix = isSticker ? ".png" : isVideoNote ? "_ptv.png" : ".jpg";
            string outPath = Path.Combine(dir, hash + suffix);
            if (File.Exists(outPath))
            {
                return outPath;
            }

            byte[]? encoded = null;
            if (isSticker)
            {
                encoded = await RenderStickerInlinePngAsync(inputPath);
            }
            else if (isVideoNote)
            {
                if (sourcePath.Length > 0 && File.Exists(sourcePath))
                {
                    StorageFile file = await StorageFile.GetFileFromPathAsync(sourcePath);
                    using StorageItemThumbnail? frame = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 512);
                    if (frame is not null)
                    {
                        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(frame);
                        if (decoder.OrientedPixelWidth >= 64 && decoder.OrientedPixelHeight >= 64)
                        {
                            encoded = await RenderVideoNoteInlinePngAsync(decoder);
                        }
                    }
                }
                if (encoded is null && thumbPath.Length > 0 && File.Exists(thumbPath))
                {
                    StorageFile thumbFile = await StorageFile.GetFileFromPathAsync(thumbPath);
                    using IRandomAccessStream stream = await thumbFile.OpenReadAsync();
                    BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
                    if (decoder.OrientedPixelWidth > 0 && decoder.OrientedPixelHeight > 0)
                    {
                        encoded = await RenderVideoNoteInlinePngAsync(decoder);
                    }
                }
            }
            else if (isVideo)
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(inputPath);
                using StorageItemThumbnail? frame = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 720);
                if (frame is not null)
                {
                    BitmapDecoder decoder = await BitmapDecoder.CreateAsync(frame);
                    if (decoder.OrientedPixelWidth >= 64 || decoder.OrientedPixelHeight >= 64)
                    {
                        encoded = await EncodeToastJpegAsync(decoder, 720);
                    }
                }
            }
            else
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(inputPath);
                using IRandomAccessStream stream = await file.OpenReadAsync();
                BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
                if (decoder.OrientedPixelWidth > 0 && decoder.OrientedPixelHeight > 0)
                {
                    encoded = await EncodeToastJpegAsync(decoder, 720);
                }
            }

            if (encoded is null || encoded.Length == 0)
            {
                return "";
            }

            string tmp = outPath + ".tmp";
            await File.WriteAllBytesAsync(tmp, encoded);
            File.Move(tmp, outPath, overwrite: true);
            PruneNotifyThumbs(dir);
            return outPath;
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>The most a picture may have, as the engine's (shape.rs).</summary>
    private const ulong MostPixels = 50_000_000;

    private static async Task<byte[]?> EncodeToastJpegAsync(BitmapDecoder decoder, uint maxSide)
    {
        uint srcW = decoder.OrientedPixelWidth;
        uint srcH = decoder.OrientedPixelHeight;
        if (srcW == 0 || srcH == 0)
        {
            return null;
        }
        if ((ulong)srcW * srcH > MostPixels)
        {
            return null;
        }
        // Made small as it is decoded: whole, a large one takes hundreds of
        // megabytes for a moment.
        double scale = Math.Min(1.0, (double)maxSide / Math.Max(srcW, srcH));
        var small = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };

        using SoftwareBitmap pixels = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            small,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);

        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet
        {
            { "ImageQuality", new BitmapTypedValue(0.85f, Windows.Foundation.PropertyType.Single) },
        };
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetSoftwareBitmap(pixels);
        await encoder.FlushAsync();

        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    /// <summary>Renders a WebP/PNG sticker at a comfortable natural size centered
    /// on a transparent 540×176 PNG canvas so Windows doesn't stretch it full-width.</summary>
    private static async Task<byte[]?> RenderStickerInlinePngAsync(string path)
    {
        const uint CanvasW = 540;
        const uint CanvasH = 176;
        const uint StickerMax = 160;

        StorageFile file = await StorageFile.GetFileFromPathAsync(path);
        using IRandomAccessStream stream = await file.OpenReadAsync();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        uint srcW = decoder.OrientedPixelWidth;
        uint srcH = decoder.OrientedPixelHeight;
        if (srcW == 0 || srcH == 0 || (ulong)srcW * srcH > MostPixels)
        {
            return null;
        }
        double scale = (double)StickerMax / Math.Max(srcW, srcH);
        uint dstW = (uint)Math.Clamp(Math.Round(srcW * scale), 1, StickerMax);
        uint dstH = (uint)Math.Clamp(Math.Round(srcH * scale), 1, StickerMax);

        PixelDataProvider data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Straight,
            new BitmapTransform
            {
                ScaledWidth = dstW,
                ScaledHeight = dstH,
                InterpolationMode = BitmapInterpolationMode.Fant,
            },
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        byte[] sticker = data.DetachPixelData();
        int rowBytes = checked((int)dstW * 4);
        if (sticker.Length < rowBytes * (int)dstH)
        {
            return null;
        }

        byte[] canvas = new byte[CanvasW * CanvasH * 4];
        int ox = (int)((CanvasW - dstW) / 2);
        int oy = (int)((CanvasH - dstH) / 2);
        for (int y = 0; y < (int)dstH; y++)
        {
            System.Buffer.BlockCopy(sticker, y * rowBytes, canvas, ((oy + y) * (int)CanvasW + ox) * 4, rowBytes);
        }

        using var output = new InMemoryRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, CanvasW, CanvasH, 96, 96, canvas);
        await encoder.FlushAsync();

        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    /// <summary>Renders a circular video note frame centered on a transparent 540×176 PNG canvas,
    /// cropping slightly inward to strip WhatsApp's baked black circle corners and adding a soft
    /// drop shadow, subtle light edge rim, and frosted Fluent play badge.</summary>
    private static async Task<byte[]?> RenderVideoNoteInlinePngAsync(BitmapDecoder decoder)
    {
        const uint CanvasW = 540;
        const uint CanvasH = 176;
        const uint CircleDia = 152;
        const double Cx = CanvasW / 2.0;
        const double Cy = CanvasH / 2.0;
        const double R = CircleDia / 2.0;
        const double PlayR = 20.0;

        uint srcW = decoder.OrientedPixelWidth;
        uint srcH = decoder.OrientedPixelHeight;
        if (srcW == 0 || srcH == 0 || (ulong)srcW * srcH > MostPixels)
        {
            return null;
        }

        // Trim 4% per side so WhatsApp's baked black corners/rim never bleed through.
        uint cropSide = (uint)Math.Max(1, Math.Round(Math.Min(srcW, srcH) * 0.92));
        double scale = (double)CircleDia / cropSide;
        double rawScaledW = Math.Round(srcW * scale);
        double rawScaledH = Math.Round(srcH * scale);
        if (rawScaledW > 16384 || rawScaledH > 16384 || rawScaledW * rawScaledH > MostPixels)
        {
            return null;
        }
        uint scaledW = Math.Max(CircleDia, (uint)rawScaledW);
        uint scaledH = Math.Max(CircleDia, (uint)rawScaledH);
        uint bx = Math.Min((scaledW - CircleDia) / 2, scaledW - CircleDia);
        uint by = Math.Min((scaledH - CircleDia) / 2, scaledH - CircleDia);

        PixelDataProvider data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Straight,
            new BitmapTransform
            {
                ScaledWidth = scaledW,
                ScaledHeight = scaledH,
                Bounds = new BitmapBounds
                {
                    X = bx,
                    Y = by,
                    Width = CircleDia,
                    Height = CircleDia,
                },
                InterpolationMode = BitmapInterpolationMode.Fant,
            },
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        byte[] framePixels = data.DetachPixelData();
        int rowBytes = checked((int)CircleDia * 4);
        if (framePixels.Length < rowBytes * (int)CircleDia)
        {
            return null;
        }

        byte[] canvas = new byte[CanvasW * CanvasH * 4];
        int minX = Math.Max(0, (int)Math.Floor(Cx - R - 10.0));
        int maxX = Math.Min((int)CanvasW - 1, (int)Math.Ceiling(Cx + R + 10.0));
        int srcLeft = (int)((CanvasW - CircleDia) / 2);
        int srcTop = (int)((CanvasH - CircleDia) / 2);
        double invTriEdgeLen = 1.0 / Math.Sqrt(14.0 * 14.0 + 8.5 * 8.5);
        double v0x = Cx - 5.5;
        double v1y = Cy + 8.5;
        double v2x = Cx + 8.5;

        static void BlendOver(ref double pr, ref double pg, ref double pb, ref double pa, double sr, double sg, double sb, double sa)
        {
            if (sa <= 0.0)
            {
                return;
            }
            double inv = 1.0 - sa;
            pr = sr * sa + pr * inv;
            pg = sg * sa + pg * inv;
            pb = sb * sa + pb * inv;
            pa = sa + pa * inv;
        }

        for (int y = 0; y < (int)CanvasH; y++)
        {
            double dy = y + 0.5 - Cy;
            double dyShadow = y + 0.5 - (Cy + 2.5);
            int sy = Math.Clamp(y - srcTop, 0, (int)CircleDia - 1);
            for (int x = minX; x <= maxX; x++)
            {
                double dx = x + 0.5 - Cx;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double dShadow = Math.Sqrt(dx * dx + dyShadow * dyShadow);

                double pr = 0.0, pg = 0.0, pb = 0.0, pa = 0.0;

                // Soft Fluent drop shadow under the floating circle.
                if (dShadow < R + 7.0)
                {
                    double t = Math.Clamp((R + 7.0 - dShadow) / 9.0, 0.0, 1.0);
                    BlendOver(ref pr, ref pg, ref pb, ref pa, 0.0, 0.0, 0.0, 0.20 * t * t);
                }

                // Anti-aliased circular video frame.
                double clipAlpha = Math.Clamp((R + 0.75 - dist) / 1.5, 0.0, 1.0);
                if (clipAlpha > 0.0)
                {
                    int sx = Math.Clamp(x - srcLeft, 0, (int)CircleDia - 1);
                    int sIdx = sy * rowBytes + sx * 4;
                    double vb = framePixels[sIdx];
                    double vg = framePixels[sIdx + 1];
                    double vr = framePixels[sIdx + 2];
                    double va = framePixels[sIdx + 3] / 255.0;
                    BlendOver(ref pr, ref pg, ref pb, ref pa, vr, vg, vb, va * clipAlpha);
                }

                // Subtle translucent white rim so the edge reads cleanly on both light and dark toasts.
                if (dist >= R - 1.75 && dist <= R + 0.75)
                {
                    double edgeT = 1.0 - Math.Abs(dist - (R - 0.5)) / 1.25;
                    if (edgeT > 0.0)
                    {
                        BlendOver(ref pr, ref pg, ref pb, ref pa, 255.0, 255.0, 255.0, 0.42 * edgeT);
                    }
                }

                // Frosted dark circular play badge centered on the frame.
                if (dist <= PlayR + 1.0)
                {
                    double discAlpha = Math.Clamp(PlayR + 0.5 - dist, 0.0, 1.0);
                    BlendOver(ref pr, ref pg, ref pb, ref pa, 16.0, 16.0, 16.0, 0.56 * discAlpha);

                    double ringT = 1.0 - Math.Abs(dist - (PlayR - 0.5)) / 1.0;
                    if (ringT > 0.0)
                    {
                        BlendOver(ref pr, ref pg, ref pb, ref pa, 255.0, 255.0, 255.0, 0.30 * ringT);
                    }

                    // Crisp anti-aliased white play triangle (v0 top-left, v1 bottom-left, v2 right tip).
                    double px = x + 0.5;
                    double py = y + 0.5;
                    double e0 = px - v0x;
                    double e1 = ((px - v0x) * -8.5 + (py - v1y) * -14.0) * invTriEdgeLen;
                    double e2 = ((px - v2x) * -8.5 + (py - Cy) * 14.0) * invTriEdgeLen;
                    double minEdge = Math.Min(e0, Math.Min(e1, e2));
                    double triAlpha = Math.Clamp(minEdge + 0.5, 0.0, 1.0);
                    if (triAlpha > 0.0)
                    {
                        BlendOver(ref pr, ref pg, ref pb, ref pa, 255.0, 255.0, 255.0, triAlpha);
                    }
                }

                if (pa > 0.0)
                {
                    int dstIdx = (y * (int)CanvasW + x) * 4;
                    canvas[dstIdx] = (byte)Math.Clamp(Math.Round(pb / pa), 0, 255);
                    canvas[dstIdx + 1] = (byte)Math.Clamp(Math.Round(pg / pa), 0, 255);
                    canvas[dstIdx + 2] = (byte)Math.Clamp(Math.Round(pr / pa), 0, 255);
                    canvas[dstIdx + 3] = (byte)Math.Clamp(Math.Round(pa * 255.0), 0, 255);
                }
            }
        }

        using var output = new InMemoryRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, CanvasW, CanvasH, 96, 96, canvas);
        await encoder.FlushAsync();

        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    private static void PruneNotifyThumbs(string dir)
    {
        try
        {
            FileInfo[] files = new DirectoryInfo(dir).GetFiles();
            if (files.Length <= 32)
            {
                return;
            }
            foreach (FileInfo old in files.OrderByDescending(file => file.LastWriteTimeUtc).Skip(24))
            {
                try
                {
                    old.Delete();
                }
                catch (Exception)
                {
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private static string Describe(Exception error) => $"0x{error.HResult:X8} {error.GetType().Name}";

    private static readonly object NoteLock = new();

    /// <summary>A line in notifications.log beside the engine's log (the last
    /// two hundred kept): what happened to a notification, never whose or
    /// what it said.</summary>
    public static void Note(string what)
    {
        try
        {
            lock (NoteLock)
            {
                string file = Path.Combine(App.DataDir, "notifications.log");
                var lines = File.Exists(file) ? File.ReadAllLines(file).TakeLast(199).ToList() : new List<string>();
                lines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {what}");
                File.WriteAllLines(file, lines);
            }
        }
        catch (Exception)
        {
            // Nowhere to write it.
        }
    }

    /// <summary>The chat was opened: its notification has done its job.</summary>
    public static void Remove(string chat)
    {
        Removed?.Invoke(chat);
        if (_registered)
        {
            _ = AppNotificationManager.Default.RemoveByTagAndGroupAsync(Tag(chat), Group);
        }
    }

    /// <summary>All that said who wrote and what: WinZap is locked.</summary>
    public static void ClearMessages()
    {
        if (_registered)
        {
            _ = AppNotificationManager.Default.RemoveByGroupAsync(Group);
        }
    }

    /// <summary>The reminders go from Windows' list too. Which were still on
    /// it (<see cref="ReminderTag"/>), not clicked nor closed; null when
    /// Windows doesn't say.</summary>
    public static async Task<HashSet<string>?> TakeRemindersAsync()
    {
        if (!_registered)
        {
            return null;
        }
        HashSet<string>? there = null;
        try
        {
            IList<AppNotification> all = await AppNotificationManager.Default.GetAllAsync();
            there = all.Where(one => one.Group == Reminders).Select(one => one.Tag).ToHashSet();
        }
        catch (Exception error)
        {
            Note($"reminders not listed: {error.GetType().Name} 0x{error.HResult:X8}");
        }
        try
        {
            await AppNotificationManager.Default.RemoveByGroupAsync(Reminders);
        }
        catch (Exception error)
        {
            Note($"reminders not removed: {error.GetType().Name} 0x{error.HResult:X8}");
        }
        return there;
    }

    /// <summary>On quitting: a click on an old notification then starts
    /// WinZap again instead of reaching a process that is gone.</summary>
    public static void Unregister()
    {
        if (_registered)
        {
            AppNotificationManager.Default.Unregister();
            _registered = false;
        }
    }

    /// <summary>Windows limits a tag's length; a chat id fits, mostly.</summary>
    private static string Tag(string chat) =>
        chat.Length <= 60 ? chat : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(chat)))[..32];
}
