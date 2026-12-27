using System.Text.RegularExpressions;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace WinZap;

/// <summary>
/// A message's text with its links and WhatsApp's formatting: an @mention
/// opens that person's chat, a web address opens in the browser; *bold*,
/// _italic_, ~strikethrough~, `code` and ```monospace```, "> " quotes and
/// "- " lists show as WhatsApp shows them. Set on a bubble's TextBlock from
/// the template (local:RichBody.Message), which builds the text's runs.
/// Messages containing fenced code blocks also render styled monospace cards
/// with a one-click Copy button via <c>local:RichBody.CodeBlocks</c>.
/// </summary>
public sealed partial class RichBody : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(RichBody), new PropertyMetadata(null, OnMessageChanged));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    /// <summary>Set, before the message, where our own words lie on the
    /// window's ground and not on our bubble (a thread): its colours are
    /// everybody's there.</summary>
    public static readonly DependencyProperty OnPaneProperty = DependencyProperty.RegisterAttached(
        "OnPane", typeof(bool), typeof(RichBody), new PropertyMetadata(false));

    public static bool GetOnPane(DependencyObject element) => element.GetValue(OnPaneProperty) is true;

    public static void SetOnPane(DependencyObject element, bool value) => element.SetValue(OnPaneProperty, value);

    /// <summary>Spaces kept after the last word, where the time then stands
    /// (TimeRoom.cs); none where it has a place of its own.</summary>
    public static readonly DependencyProperty TimeRoomProperty = DependencyProperty.RegisterAttached(
        "TimeRoom", typeof(string), typeof(RichBody), new PropertyMetadata("", (element, _) =>
        {
            if (element is TextBlock block)
            {
                KeepRoom(block);
            }
        }));

    public static string GetTimeRoom(DependencyObject element) => element.GetValue(TimeRoomProperty) as string ?? "";

    public static void SetTimeRoom(DependencyObject element, string value) => element.SetValue(TimeRoomProperty, value);

    /// <summary>The run those spaces are.</summary>
    private static readonly DependencyProperty RoomRunProperty = DependencyProperty.RegisterAttached(
        "RoomRun", typeof(object), typeof(RichBody), new PropertyMetadata(null));

    private static void KeepRoom(TextBlock block)
    {
        string room = GetTimeRoom(block);
        if (block.GetValue(RoomRunProperty) is Run kept)
        {
            if (kept.Text != room)
            {
                kept.Text = room;
            }
        }
        // Words first: a bubble is given its message and this in any order.
        else if (room.Length > 0 && block.Inlines.Count > 0)
        {
            var run = new Run { Text = room, FontSize = TimeRoom.Size };
            block.Inlines.Add(run);
            block.SetValue(RoomRunProperty, run);
        }
    }

    /// <summary>No words any more, and no room after them.</summary>
    private static void Empty(TextBlock block)
    {
        block.Inlines.Clear();
        block.ClearValue(RoomRunProperty);
    }

    private static bool _leavingRoom;

    /// <summary>What is selected ends with the last word: the spaces after it
    /// were coloured too, under the time. Dragged from there, it starts at
    /// that word's end (a selection is given its fixed end first).</summary>
    private static void LeaveRoom(TextBlock block)
    {
        if (_leavingRoom || block.GetValue(RoomRunProperty) is not Run { Text.Length: > 0 } room)
        {
            return;
        }
        _leavingRoom = true;
        try
        {
            TextPointer edge = room.ContentStart;
            if (block.SelectionStart is not TextPointer from || block.SelectionEnd is not TextPointer to || to.Offset <= edge.Offset)
            {
                return;
            }
            block.Select(from.Offset < edge.Offset ? from : edge, edge);
        }
        catch (Exception)
        {
            // The text changed under it (a bubble reused): nothing to do.
        }
        finally
        {
            _leavingRoom = false;
        }
    }

    /// <summary>Copied (Ctrl+C, Ctrl+Insert), the words go without the
    /// spaces after them.</summary>
    private static void CopyBare(object sender, KeyRoutedEventArgs args)
    {
        if (sender is not TextBlock block || args.Key is not (VirtualKey.C or VirtualKey.Insert)
            || !InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down))
        {
            return;
        }
        string words = block.SelectedText;
        string bare = TimeRoom.Bare(words);
        // Without them in it, the text's own copying does.
        if (bare.Length == 0 || !TimeRoom.Is(words[bare.Length..]))
        {
            return;
        }
        args.Handled = true;
        try
        {
            var package = new DataPackage();
            package.SetText(bare);
            Clipboard.SetContent(package);
        }
        catch (Exception)
        {
            // Another program holds the clipboard.
        }
    }

    /// <summary>Whether its words are on our bubble, in the bubble's colours.</summary>
    private static bool OnOurs(TextBlock block, MessageItem message) => message.FromMe && !GetOnPane(block);

    public static readonly DependencyProperty CodeBlocksProperty = DependencyProperty.RegisterAttached(
        "CodeBlocks", typeof(MessageItem), typeof(RichBody), new PropertyMetadata(null, OnCodeBlocksChanged));

    public static MessageItem? GetCodeBlocks(DependencyObject element) => (MessageItem?)element.GetValue(CodeBlocksProperty);

    public static void SetCodeBlocks(DependencyObject element, MessageItem? value) => element.SetValue(CodeBlocksProperty, value);

    /// <summary>A mention was clicked: (id, name).</summary>
    public static event Action<string, string>? MentionClicked;

    /// <summary>A WhatsApp link in a message was clicked: WinZap opens it.</summary>
    public static event Action<string>? WhatsAppLinkClicked;

    [GeneratedRegex(@"(?<![\p{L}\p{N}_])@all(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase)]
    private static partial Regex Everyone();

    /// <summary>Whether text contains an @all group mention.</summary>
    public static bool MentionsAll(string text) => text.Length > 0 && Everyone().IsMatch(text);

    [GeneratedRegex(@"(https?://|www\.)[^\s<>""]+", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();

    /// <summary>WhatsApp's formatting: ```monospace``` over lines, `code`,
    /// *bold*, _italic_ and ~strikethrough~ on a line, each only where its
    /// marks sit at a word's edges (so snake_case and addresses stay as they
    /// are); "> " quotes and "- "/"* " lists at a line's start.</summary>
    [GeneratedRegex(@"```([\s\S]+?)```")]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"(?<!`)`([^`\n]+)`(?!`)")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"(?<![\p{L}\p{N}*])\*([^\s*](?:[^\n*]*[^\s*])?)\*(?![\p{L}\p{N}*])")]
    private static partial Regex Bold();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_])_([^\s_](?:[^\n_]*[^\s_])?)_(?![\p{L}\p{N}_])")]
    private static partial Regex Italic();

    [GeneratedRegex(@"(?<![\p{L}\p{N}~])~([^\s~](?:[^\n~]*[^\s~])?)~(?![\p{L}\p{N}~])")]
    private static partial Regex Strike();

    /// <summary>The words without WhatsApp's formatting marks ("*bold*" →
    /// "bold"), as one-line previews show them.</summary>
    public static string Plain(string text)
    {
        if (text.IndexOfAny(['*', '_', '~', '`']) < 0)
        {
            return text;
        }
        text = CodeBlock().Replace(text, "$1");
        text = InlineCode().Replace(text, "$1");
        text = Bold().Replace(text, "$1");
        text = Italic().Replace(text, "$1");
        return Strike().Replace(text, "$1");
    }

    [Flags]
    private enum Look
    {
        None = 0,
        Bold = 1,
        Italic = 2,
        Strike = 4,
        Mono = 8,
        Quote = 16,
    }

    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");

    /// <summary>True when <paramref name="text"/> contains at least one fenced ```code``` block.</summary>
    public static bool ContainsCodeBlock(string text) =>
        text.Length >= 7 && text.IndexOf("```", StringComparison.Ordinal) >= 0 && CodeBlock().IsMatch(text);

    private static void OnMessageChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not TextBlock block)
        {
            return;
        }
        // A word double-clicked and dragged on selects word by word (WordDrag).
        if (WordDrag.Attach(block))
        {
            block.PreviewKeyDown += CopyBare;
            // Right after the text's own handling of a press, a drag, two
            // clicks or a key, before any of it is drawn. That the selection
            // changed is told of later, sometimes a frame too late: dragged
            // past the last word, the colour came and went under the time.
            block.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => LeaveRoom(block)), true);
            block.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, moved) =>
            {
                if (moved.Pointer.IsInContact)
                {
                    LeaveRoom(block);
                }
            }), true);
            block.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((_, _) => LeaveRoom(block)), true);
            block.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => LeaveRoom(block)), true);
            // And whatever else selects.
            block.SelectionChanged += (_, _) => LeaveRoom(block);
        }
        Empty(block);
        if (args.NewValue is not MessageItem message)
        {
            return;
        }
        string text = message.BodyText;
        // A very long one: its start, and "Read more", as WhatsApp's.
        if (message.TextExpanded || Shortened(text) is not string start)
        {
            PopulateTextBlock(block, message, text);
            KeepRoom(block);
            return;
        }
        PopulateTextBlock(block, message, start);
        block.Inlines.Add(new Run { Text = "… " });
        Brush? moreBrush = OnOurs(block, message) ? MessageItem.OwnLink : message.AccentTextBrush;
        var more = new Hyperlink
        {
            Foreground = moreBrush,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            UnderlineStyle = UnderlineStyle.None,
        };
        more.Inlines.Add(new Run { Text = Strings.T("Read more"), Foreground = moreBrush });
        more.Click += (_, _) =>
        {
            message.TextExpanded = true;
            // Still this message's (a recycled bubble has another by now).
            if (ReferenceEquals(GetMessage(block), message))
            {
                Empty(block);
                PopulateTextBlock(block, message, text);
                KeepRoom(block);
            }
        };
        block.Inlines.Add(more);
        KeepRoom(block);
    }

    /// <summary>Longer than this, a message shows its start and "Read more".</summary>
    private const int ReadMoreChars = 1200;

    /// <summary>Or with more lines than this.</summary>
    private const int ReadMoreLines = 24;

    /// <summary>A very long text's start, cut at a word's end (or its
    /// <see cref="ReadMoreLines"/>th line's); null when it's short enough to
    /// show whole, or only a little longer.</summary>
    internal static string? Shortened(string text)
    {
        if (text.Length <= ReadMoreChars && text.Count(c => c == '\n') < ReadMoreLines)
        {
            return null;
        }
        int cut = text.Length;
        int lines = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' && ++lines == ReadMoreLines)
            {
                cut = i;
                break;
            }
        }
        if (cut > ReadMoreChars)
        {
            int space = text.LastIndexOfAny([' ', '\n'], ReadMoreChars);
            cut = space > ReadMoreChars * 3 / 4 ? space : ReadMoreChars;
        }
        // Only a little more: all of it.
        if (text.Length - cut < 120)
        {
            return null;
        }
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }
        return text[..cut].TrimEnd();
    }

    private static void OnCodeBlocksChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not StackPanel host)
        {
            return;
        }
        host.Children.Clear();
        host.Spacing = 6;
        if (args.NewValue is not MessageItem message || !message.HasCodeBlocks)
        {
            return;
        }
        string text = message.BodyText;
        if (text.Length == 0)
        {
            return;
        }
        int pos = 0;
        foreach (Match match in CodeBlock().Matches(text))
        {
            if (match.Index > pos)
            {
                string prose = text[pos..match.Index].Trim('\r', '\n');
                if (prose.Length > 0)
                {
                    var proseBlock = new TextBlock
                    {
                        FontSize = 15,
                        ContextFlyout = null,
                        IsTextSelectionEnabled = true,
                        TextWrapping = TextWrapping.Wrap,
                    };
                    if (message.FromMe)
                    {
                        proseBlock.Foreground = MessageItem.OwnText;
                    }
                    PopulateTextBlock(proseBlock, message, prose);
                    host.Children.Add(proseBlock);
                }
            }
            (string lang, string code) = ExtractCodeFence(match.Groups[1].Value);
            host.Children.Add(BuildCodeCard(message, lang, code));
            pos = match.Index + match.Length;
        }
        if (pos < text.Length)
        {
            string tail = text[pos..].Trim('\r', '\n');
            if (tail.Length > 0)
            {
                var tailBlock = new TextBlock
                {
                    FontSize = 15,
                    ContextFlyout = null,
                    IsTextSelectionEnabled = true,
                    TextWrapping = TextWrapping.Wrap,
                };
                if (message.FromMe)
                {
                    tailBlock.Foreground = MessageItem.OwnText;
                }
                PopulateTextBlock(tailBlock, message, tail);
                host.Children.Add(tailBlock);
            }
        }
    }

    /// <summary>Splits an optional language tag on the first line of a ``` fenced block
    /// (e.g. ```csharp\n...```) from the code body.</summary>
    internal static (string Language, string Code) ExtractCodeFence(string inner)
    {
        string normalized = inner.Replace("\r\n", "\n");
        int nl = normalized.IndexOf('\n');
        string lang = "";
        string code = normalized;
        if (nl > 0 && nl <= 24)
        {
            string first = normalized[..nl].Trim();
            if (first.Length > 0 && first.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '+' or '#' or '.' or '-'))
            {
                lang = first;
                code = normalized[(nl + 1)..];
            }
        }
        // Trim at most one leading and one trailing blank newline added by fence formatting.
        if (code.StartsWith('\n'))
        {
            code = code[1..];
        }
        if (code.EndsWith('\n'))
        {
            code = code[..^1];
        }
        return (lang, code);
    }

    private static Border BuildCodeCard(MessageItem message, string language, string code)
    {
        Brush? subtleBrush = message.FromMe ? MessageItem.OwnSubtle : Resource("TextFillColorSecondaryBrush");
        Brush? textBrush = message.FromMe ? MessageItem.OwnText : null;

        var header = new Grid
        {
            Padding = new Thickness(10, 4, 6, 4),
            BorderBrush = Resource("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(new TextBlock
        {
            Text = language.Length > 0 ? language : Strings.T("Code"),
            FontFamily = MonoFont,
            FontSize = 11.5,
            Foreground = subtleBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var copyIcon = new FontIcon { Glyph = "\uE8C8", FontSize = 11.5, Foreground = subtleBrush };
        var copyLabel = new TextBlock { Text = Strings.T("Copy"), FontSize = 11.5, Foreground = subtleBrush };
        var copyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        copyRow.Children.Add(copyIcon);
        copyRow.Children.Add(copyLabel);

        var copyBtn = new Button
        {
            Content = copyRow,
            Tag = "codecopy",
            Padding = new Thickness(8, 3, 8, 3),
            MinHeight = 0,
            MinWidth = 0,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
        };
        Cursors.Hand(copyBtn);
        copyBtn.Click += (_, _) =>
        {
            try
            {
                var pkg = new DataPackage();
                pkg.SetText(code);
                Clipboard.SetContent(pkg);
                copyIcon.Glyph = "\uE73E";
                copyLabel.Text = Strings.T("Copied");
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    copyIcon.Glyph = "\uE8C8";
                    copyLabel.Text = Strings.T("Copy");
                };
                timer.Start();
            }
            catch (Exception)
            {
            }
        };
        Grid.SetColumn(copyBtn, 1);
        header.Children.Add(copyBtn);

        var codeText = new TextBlock
        {
            Text = code,
            FontFamily = MonoFont,
            FontSize = 13,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.NoWrap,
        };
        if (textBrush is not null)
        {
            codeText.Foreground = textBrush;
        }
        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            Padding = new Thickness(10, 8, 10, 8),
            Content = codeText,
        };

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(scroller);

        return new Border
        {
            MinWidth = 220,
            MaxWidth = 460,
            CornerRadius = new CornerRadius(8),
            Background = message.DocCardBrush,
            BorderBrush = Resource("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }

    private static void PopulateTextBlock(TextBlock block, MessageItem message, string text)
    {
        // One to three emoji alone show big, as WhatsApp's.
        block.FontSize = EmojiOnlySize(text) ?? 15;
        // Written from right to left (Arabic, Hebrew), its lines start on the right.
        block.TextAlignment = TextAlignment.DetectFromContent;
        // Where each link is: (start, length, mention id or null for a web address).
        var found = new List<(int Start, int Length, string? Id, string Name)>();
        foreach ((string id, string name) in message.Mentioned)
        {
            string tag = "@" + name;
            for (int at = text.IndexOf(tag, StringComparison.Ordinal); at >= 0; at = text.IndexOf(tag, at + tag.Length, StringComparison.Ordinal))
            {
                found.Add((at, tag.Length, id, name));
            }
        }
        // "@all" in a group: everyone was mentioned (shown as a mention, not a link).
        if (message.Chat.EndsWith("@g.us", StringComparison.Ordinal))
        {
            foreach (Match match in Everyone().Matches(text))
            {
                found.Add((match.Index, match.Length, "", match.Value[1..]));
            }
        }
        foreach (Match match in WebAddress().Matches(text))
        {
            // A sentence's full stop or unbalanced closing bracket is not part of the address.
            string address = TrimUrlTrailing(match.Value);
            found.Add((match.Index, address.Length, null, address));
        }
        // Each character's link (one at a time, the first that starts there).
        var links = new List<(int Start, int Length, string? Id, string Name)>();
        int[] linkOf = new int[text.Length];
        Array.Fill(linkOf, -1);
        int covered = 0;
        foreach (var link in found.OrderBy(link => link.Start))
        {
            if (link.Start < covered)
            {
                continue;
            }
            for (int at = link.Start; at < link.Start + link.Length; at++)
            {
                linkOf[at] = links.Count;
            }
            links.Add(link);
            covered = link.Start + link.Length;
        }

        (Look[] looks, bool[] hidden, Dictionary<int, string> before) = Formatting(text, linkOf);
        // Under a link's card an address goes without its "https://".
        foreach ((int start, _, string? id, string address) in links)
        {
            if (message.HasLinkPreview && id is null && address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Array.Fill(hidden, true, start, "https://".Length);
            }
        }

        Brush? linkBrush = OnOurs(block, message) ? MessageItem.OwnLink : message.AccentTextBrush;
        Brush? quoteBrush = OnOurs(block, message) ? MessageItem.OwnSubtle : Resource("TextFillColorSecondaryBrush");
        Hyperlink? open = null;
        int openLink = -1;
        var run = new System.Text.StringBuilder();
        Look runLook = Look.None;
        int runLink = -1;
        void Flush()
        {
            if (run.Length == 0)
            {
                return;
            }
            Run piece = Styled(run.ToString(), runLook, quoteBrush);
            run.Clear();
            if (runLink < 0)
            {
                open = null;
                openLink = -1;
                block.Inlines.Add(piece);
                return;
            }
            if (open is null || openLink != runLink)
            {
                (int Start, int Length, string? Id, string Name) target = links[runLink];
                open = LinkFor(target, linkBrush);
                openLink = runLink;
                block.Inlines.Add(open);
            }
            // The words' own colour, not only the link's: under the pointer
            // WinUI gives a link the app's accent, whatever colour it was set
            // to, which some bubbles' colours swallow. (Its line still goes.)
            if (!runLook.HasFlag(Look.Quote))
            {
                piece.Foreground = linkBrush;
            }
            open.Inlines.Add(piece);
        }
        for (int at = 0; at < text.Length; at++)
        {
            if (before.TryGetValue(at, out string? prefix))
            {
                Flush();
                block.Inlines.Add(new Run { Text = prefix, Foreground = quoteBrush });
                open = null;
                openLink = -1;
            }
            if (hidden[at])
            {
                continue;
            }
            if (looks[at] != runLook || linkOf[at] != runLink)
            {
                Flush();
                runLook = looks[at];
                runLink = linkOf[at];
            }
            run.Append(text[at]);
        }
        Flush();
    }

    /// <summary>Each character's look, which marks are hidden, and what goes
    /// before a line (a quote's bar, a list's bullet). Marks inside a link
    /// stay as they are; nothing is formatted inside ```monospace```.</summary>
    private static (Look[] Looks, bool[] Hidden, Dictionary<int, string> Before) Formatting(string text, int[] linkOf)
    {
        int length = text.Length;
        var looks = new Look[length];
        var hidden = new bool[length];
        var before = new Dictionary<int, string>();
        var code = new bool[length];
        foreach (Match match in CodeBlock().Matches(text))
        {
            int open = match.Index;
            int close = match.Index + match.Length - 3;
            if (linkOf[open] >= 0 || linkOf[close] >= 0)
            {
                continue;
            }
            for (int at = open; at < match.Index + match.Length; at++)
            {
                code[at] = true;
                hidden[at] = at < open + 3 || at >= close;
                looks[at] |= Look.Mono;
            }
        }
        foreach ((Regex pattern, Look look) in new (Regex, Look)[] { (InlineCode(), Look.Mono), (Bold(), Look.Bold), (Italic(), Look.Italic), (Strike(), Look.Strike) })
        {
            foreach (Match match in pattern.Matches(text))
            {
                int open = match.Index;
                int close = match.Index + match.Length - 1;
                if (code[open] || code[close] || linkOf[open] >= 0 || linkOf[close] >= 0 || hidden[open] || hidden[close])
                {
                    continue;
                }
                hidden[open] = true;
                hidden[close] = true;
                for (int at = open + 1; at < close; at++)
                {
                    looks[at] |= look;
                    if (look == Look.Mono)
                    {
                        code[at] = true;
                    }
                }
            }
        }
        // A line's start: "> " a quote (its bar, its words greyed), "- " or
        // "* " a list's item (a bullet).
        for (int start = 0; start < length; start = text.IndexOf('\n', start) is int next and >= 0 ? next + 1 : length)
        {
            if (code[start] || linkOf[start] >= 0)
            {
                continue;
            }
            ReadOnlySpan<char> line = text.AsSpan(start);
            if (line.StartsWith("> "))
            {
                hidden[start] = true;
                hidden[start + 1] = true;
                before[start] = "\u258E ";
                int end = text.IndexOf('\n', start);
                for (int at = start; at < (end < 0 ? length : end); at++)
                {
                    looks[at] |= Look.Quote;
                }
            }
            else if ((line.StartsWith("- ") || line.StartsWith("* ")) && !hidden[start])
            {
                hidden[start] = true;
                before[start] = "\u2022";
            }
            else if (NumberedListPrefix(line) is int numLen && !hidden[start])
            {
                for (int i = 0; i < numLen; i++)
                {
                    hidden[start + i] = true;
                }
                before[start] = "  " + line[..numLen].ToString();
            }
        }
        return (looks, hidden, before);
    }

    /// <summary>Length of a numbered-list prefix like "1. " or "12. " at the
    /// start of a line (0 when none).</summary>
    private static int? NumberedListPrefix(ReadOnlySpan<char> line)
    {
        int digits = 0;
        while (digits < 3 && digits < line.Length && char.IsAsciiDigit(line[digits]))
        {
            digits++;
        }
        if (digits > 0 && digits + 1 < line.Length && line[digits] == '.' && line[digits + 1] == ' ')
        {
            return digits + 2;
        }
        return null;
    }

    /// <summary>How big a message of one, two or three emoji alone is shown
    /// (the bigger the fewer, as WhatsApp's); null for anything else.</summary>
    internal static double? EmojiOnlySize(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || text.Length > 48)
        {
            return null;
        }
        int count = 0;
        System.Globalization.TextElementEnumerator elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            string element = (string)elements.Current;
            if (string.IsNullOrWhiteSpace(element))
            {
                continue;
            }
            if (!IsEmoji(element) || ++count > 3)
            {
                return null;
            }
        }
        return count switch { 1 => 48, 2 => 40, 3 => 32, _ => null };
    }

    /// <summary>A picture character (and its skin tone, joiners, flag or
    /// keycap); not a letter, digit or symbol drawn as text.</summary>
    private static bool IsEmoji(string element)
    {
        if (char.IsSurrogate(element[0]) && (element.Length < 2 || !char.IsSurrogatePair(element[0], element[1])))
        {
            return false;
        }
        int first = char.ConvertToUtf32(element, 0);
        return first >= 0x1F000
            || first is >= 0x2600 and <= 0x27BF or >= 0x2300 and <= 0x23FF or >= 0x2B00 and <= 0x2BFF
            || element.Contains('\uFE0F') || element.Contains('\u20E3');
    }

    private static Run Styled(string text, Look look, Brush? quoteBrush)
    {
        var run = new Run { Text = text };
        if (look.HasFlag(Look.Bold))
        {
            run.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
        }
        if (look.HasFlag(Look.Italic))
        {
            run.FontStyle = Windows.UI.Text.FontStyle.Italic;
        }
        if (look.HasFlag(Look.Strike))
        {
            run.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
        }
        if (look.HasFlag(Look.Mono))
        {
            run.FontFamily = MonoFont;
        }
        if (look.HasFlag(Look.Quote))
        {
            run.Foreground = quoteBrush;
        }
        return run;
    }

    /// <summary>A mention (opens the person's chat) or a web address (opens in
    /// the browser, or a WhatsApp link in WinZap).</summary>
    private static Hyperlink LinkFor((int Start, int Length, string? Id, string Name) link, Brush? brush)
    {
        var hyperlink = new Hyperlink
        {
            Foreground = brush,
            FontWeight = link.Id is null ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold,
            UnderlineStyle = link.Id is null ? UnderlineStyle.Single : UnderlineStyle.None,
        };
        if (link.Id is { Length: > 0 } id)
        {
            string name = link.Name;
            hyperlink.Click += (_, _) => MentionClicked?.Invoke(id, name);
        }
        else if (Uri.TryCreate(link.Name.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + link.Name : link.Name, UriKind.Absolute, out Uri? uri))
        {
            // A WhatsApp link (a group's invite, a number's chat) opens
            // in WinZap, as in WhatsApp; others in the browser.
            if (WhatsAppLinkClicked is not null && WhatsAppLinks.Parse(uri.OriginalString) is { Kind: not "web" })
            {
                hyperlink.Click += (_, _) => WhatsAppLinkClicked?.Invoke(uri.OriginalString);
            }
            else
            {
                hyperlink.NavigateUri = uri;
            }
            ToolTipService.SetToolTip(hyperlink, uri.ToString());
        }
        return hyperlink;
    }

    /// <summary>Trims trailing sentence punctuation from a matched URL while keeping
    /// balanced closing parentheses (such as Wikipedia links ending in <c>_(bar)</c>).</summary>
    internal static string TrimUrlTrailing(string raw)
    {
        int end = raw.Length;
        while (end > 0)
        {
            char c = raw[end - 1];
            if (c is '.' or ',' or '!' or '?' or ';' or ':' or '"' or '\'')
            {
                end--;
            }
            else if (c == ')')
            {
                int open = 0;
                int close = 0;
                for (int i = 0; i < end; i++)
                {
                    if (raw[i] == '(')
                    {
                        open++;
                    }
                    else if (raw[i] == ')')
                    {
                        close++;
                    }
                }
                if (close > open)
                {
                    end--;
                }
                else
                {
                    break;
                }
            }
            else
            {
                break;
            }
        }
        return raw[..end];
    }

    private static Brush? Resource(string key) => Theme.Brush(key);
}
