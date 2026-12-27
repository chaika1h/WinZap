using System.Globalization;
using System.Text;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace WinZap;

/// <summary>
/// Linking WinZap to the phone, on one card from the code to the chats: what
/// to do on the left, and on the right what it is done with: the code the
/// phone scans, or our number and the code to type on the phone. Once it is
/// linked, the same card says so and fills with the chats as they come.
/// </summary>
internal sealed class LinkCard
{
    private enum Step
    {
        /// <summary>No code yet.</summary>
        Waiting,
        NoCode,
        Scan,
        Number,
        Typed,
        Linked,
        Chats,
    }

    private const double Wide = 900, Narrow = 420, Side = 316, Quiet = 20, PaperSide = Side - Quiet * 2;
    /// <summary>How long a code may take to come before we say it doesn't.</summary>
    private const int PatienceMs = 15_000;
    /// <summary>The code's ink: hardly more than black, or a camera in the
    /// dark wouldn't make it out.</summary>
    private static readonly Windows.UI.Color CodeInk = Windows.UI.Color.FromArgb(0xFF, 0x10, 0x23, 0x1D);
    /// <summary>One that is still to come: its eyes, the rest of it, and what
    /// is said of it.</summary>
    private static readonly Windows.UI.Color CodeGrey = Windows.UI.Color.FromArgb(0xFF, 0xC3, 0xCE, 0xC9);
    private static readonly Windows.UI.Color CodePale = Windows.UI.Color.FromArgb(0xFF, 0xCF, 0xD9, 0xD5);
    private static readonly Windows.UI.Color CodeWords = Windows.UI.Color.FromArgb(0xFF, 0x3F, 0x4B, 0x46);
    /// <summary>How wide a code's eye is, in squares.</summary>
    private const int Eye = 7;
    /// <summary>The wave over a code to come: how many parts it goes over one
    /// after another, and how long it takes.</summary>
    private const int WaveBands = 12, WaveMs = 1800;
    private const int ShownChats = 5;
    private const double ChatHeight = 59;
    /// <summary>From one chat's coming to the next one's.</summary>
    private const int RowMs = 90;

    /// <summary>A code to type is wanted, for this number (digits only).</summary>
    public event Action<string>? NumberGiven;
    /// <summary>The code to scan is wanted after all.</summary>
    public event Action? ScanWanted;
    public event Action? RetryWanted;
    public event Action? LogOutWanted;

    /// <summary>All of it, over the window.</summary>
    public ScrollViewer View { get; }

    private readonly Border _card;
    private readonly Grid _halves = new();
    private readonly Grid _left = new();
    private readonly Border _right = new();
    private readonly TextBlock _title;
    private readonly TextBlock _lead;
    private readonly Border _body = new();
    private readonly Border _foot = new();
    private Step _step = Step.Waiting;
    private bool _narrow;

    private readonly DispatcherTimer _patience = new() { Interval = TimeSpan.FromMilliseconds(PatienceMs) };
    private readonly DispatcherTimer _good = new();

    // The code to scan: kept while the number is asked for, it is there at once.
    private int _size;
    private string _modules = "";
    private Grid? _paper;

    private PhoneBox? _number;
    private Grid? _numberSays;
    private Button? _ask;
    /// <summary>A code to type was asked for, and isn't here yet.</summary>
    private bool _asking;
    private string _digits = "";

    private ProgressBar? _bar;
    private TextBlock? _percent;
    private Grid? _recentMark;
    /// <summary>The places for the chats.</summary>
    private readonly List<(Grid Row, FrameworkElement Ghost, bool Taken)> _rows = [];
    /// <summary>Lets go of the chats on it, whose names and pictures they
    /// follow.</summary>
    private Action? _unfollow;
    /// <summary>The last way that was tried was by our number.</summary>
    private bool _byNumber;

    public LinkCard()
    {
        // The countries' names and numbers, read by the time they are wanted.
        _ = Task.Run(() => Phone.Lands.Count);
        _title = InfoPieces.Words("", 26, strong: true);
        _title.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level1);
        _lead = InfoPieces.Words("", 14, second: true);
        _lead.TextWrapping = TextWrapping.Wrap;
        _lead.LineHeight = 21;
        _lead.Margin = new Thickness(0, 14, 0, 0);

        Grid head = InfoPieces.Columns(14, (Logo.Make(40), false), (_title, true));
        head.Padding = new Thickness(0);
        foreach (GridLength height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
        {
            _left.RowDefinitions.Add(new RowDefinition { Height = height });
        }
        _left.Children.Add(head);
        Put(_left, _lead, 1);
        Put(_left, _body, 2);
        Put(_left, _foot, 4);

        _halves.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _halves.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _halves.RowDefinitions.Add(new RowDefinition());
        _halves.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _halves.Children.Add(_left);
        _halves.Children.Add(_right);

        _card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Background = Theme.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            Child = _halves,
        };
        var kept = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 8,
            Margin = new Thickness(0, 22, 0, 0),
        };
        TextBlock private_ = InfoPieces.Words(Strings.T("Your messages stay on this PC, encrypted. WinZap has no server."), 13, second: true);
        private_.TextWrapping = TextWrapping.Wrap;
        private_.MaxWidth = Narrow - 40;
        kept.Children.Add(FluentIcons.Make(FluentIcons.Lock, 15, Theme.Brush("TextFillColorSecondaryBrush")));
        kept.Children.Add(private_);
        var all = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(24, 16, 24, 40),
            Children = { _card, kept },
        };
        View = new ScrollViewer
        {
            Content = all,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        View.SizeChanged += (_, args) =>
        {
            private_.MaxWidth = Math.Max(Narrow - 40, args.NewSize.Width - 120);
            Lay(args.NewSize.Width < Wide + 48);
        };
        Lay(false);

        _patience.Tick += (_, _) =>
        {
            _patience.Stop();
            if (_step == Step.Waiting)
            {
                Go(Step.NoCode);
            }
        };
        _good.Tick += (_, _) =>
        {
            _good.Stop();
            if (_step == Step.Typed)
            {
                NumberFailed("expired");
            }
        };
        Fill();
    }

    /// <summary>Whether it waits for the phone still.</summary>
    public bool Linking => _step < Step.Linked;

    /// <summary>By our number, not by scanning a code.</summary>
    public bool ByNumber => _step is Step.Number or Step.Typed;

    /// <summary>A code to type is out, or was asked for: over a connection
    /// that has to last.</summary>
    public bool TypedAsked => _step == Step.Typed || (_step == Step.Number && _asking);

    /// <summary>It gave up waiting for a code.</summary>
    public bool WithoutCode => _step == Step.NoCode;

    // --- what happens -----------------------------------------------------------

    /// <summary>A code is being fetched.</summary>
    public void Wait()
    {
        _modules = "";
        _good.Stop();
        if (_step == Step.Scan && _paper is not null)
        {
            // The code there was is no good any more: it fades back.
            _step = Step.Waiting;
            Change(Coming(), Asking());
        }
        else if (_step != Step.Waiting || _paper is null)
        {
            Go(Step.Waiting);
        }
        _patience.Stop();
        _patience.Start();
    }

    /// <summary>The code to scan, or the next one in its place.</summary>
    public void ShowCode(int size, string modules)
    {
        _patience.Stop();
        (_size, _modules) = (size, modules);
        if (_step is Step.Number or Step.Typed)
        {
            return;
        }
        if (_step is Step.Scan or Step.Waiting && _paper is not null)
        {
            _step = Step.Scan;
            Change(Code());
        }
        else
        {
            Go(Step.Scan);
        }
    }

    /// <summary>Something else on the paper: it fades in over what was there,
    /// which fades out under it.</summary>
    private void Change(params FrameworkElement[] to)
    {
        Grid paper = _paper!;
        FrameworkElement[] before = paper.Children.Cast<FrameworkElement>().ToArray();
        foreach (FrameworkElement what in to)
        {
            paper.Children.Add(what);
            Motion.FadeIn(what);
        }
        foreach (FrameworkElement what in before)
        {
            Motion.Fade(what, 0, Motion.Slow, Motion.EasyEase, () => paper.Children.Remove(what));
        }
    }

    /// <summary>The code to type on the phone came.</summary>
    public void ShowTyped(string code, int seconds)
    {
        if (_step is not (Step.Number or Step.Typed))
        {
            return;
        }
        Go(Step.Typed);
        Beside(Typed(code));
        _good.Stop();
        _good.Interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 30, 600));
        _good.Start();
    }

    /// <summary>There is no code to type, or it is no good any more.</summary>
    public void NumberFailed(string why)
    {
        if (_step is not (Step.Number or Step.Typed))
        {
            return;
        }
        _good.Stop();
        if (_step == Step.Typed)
        {
            Go(Step.Number);
        }
        _asking = false;
        Say(FluentIcons.Info, why switch
        {
            "expired" => Strings.T("That code has expired. Get a new one."),
            "number" => Strings.T("That isn't a phone number"),
            "refused" => Strings.T("WhatsApp didn't give a code. Check the number, or wait a little."),
            _ => Strings.T("There is no connection. Try again in a moment."),
        }, trouble: true);
    }

    /// <summary>The phone has linked us.</summary>
    public void Linked()
    {
        _patience.Stop();
        _good.Stop();
        Go(Step.Linked);
    }

    /// <summary>The first chats are on their way.</summary>
    public void WaitForChats()
    {
        _patience.Stop();
        _good.Stop();
        if (_step != Step.Chats)
        {
            Go(Step.Chats);
        }
    }

    public void Progress(int percent)
    {
        if (percent > 0 && _bar is not null && _percent is not null)
        {
            // Never backwards, though batches may come out of order.
            _bar.IsIndeterminate = false;
            _bar.Value = Math.Max(_bar.Value, Math.Clamp(percent, 0, 100));
            _percent.Text = Strings.F($"{_bar.Value:0}%");
            if (_bar.Value >= 100 && _recentMark is Grid mark)
            {
                // The recent chats are all here: done, as the line over it.
                _recentMark = null;
                Border tick = Tick(24);
                mark.Children.Clear();
                mark.Children.Add(tick);
                Motion.PopIn(tick);
            }
        }
    }

    /// <summary>The first chats, as many as the card has rows for. Their names
    /// come on their own, a moment after them, and a row of numbers says
    /// nothing to anybody.</summary>
    /// <param name="named">Only with a name; null while too few have one.</param>
    public static List<ChatItem>? First(IEnumerable<ChatItem> chats, bool named)
    {
        // Not the ones hidden behind a lock or put away.
        List<ChatItem> top = chats.Where(chat => !chat.Locked && !chat.Archived).Take(ShownChats * 2).ToList();
        List<ChatItem> first = top.Where(Named).Take(ShownChats).ToList();
        if (first.Count == Math.Min(ShownChats, top.Count))
        {
            return first;
        }
        // Those with a number, then; a private id (@lid) isn't even that.
        return named ? null : top.Where(chat => Named(chat) || !chat.Id.EndsWith("@lid", StringComparison.Ordinal)).Take(ShownChats).ToList();

        static bool Named(ChatItem chat) => chat.AvatarName.Length > 0;
    }

    /// <summary>The first chats are here: each takes the place of a grey
    /// row, one after another.</summary>
    public void Came(List<ChatItem> first)
    {
        for (int place = 0; place < Math.Min(first.Count, _rows.Count); place++)
        {
            Arrive(place, first[place]);
        }
    }

    /// <summary>How long the rows take to come in and be seen.</summary>
    public int ArrivalMs => _rows.Count(row => row.Taken) is var here and > 0 ? 650 + here * RowMs : 0;

    /// <summary>Not looked at any more: nothing of it goes on.</summary>
    public void Rest()
    {
        _patience.Stop();
        _good.Stop();
        _unfollow?.Invoke();
        _unfollow = null;
        _right.Child = null;
        _body.Child = null;
        _recentMark = null;
        _rows.Clear();
        _paper = null;
        _modules = "";
        _digits = "";
        _step = Step.Waiting;
    }

    // --- the card ---------------------------------------------------------------

    private static void Put(Grid grid, FrameworkElement what, int row)
    {
        Grid.SetRow(what, row);
        grid.Children.Add(what);
    }

    /// <summary>Side by side, or in a narrow window one under the other.</summary>
    private void Lay(bool narrow)
    {
        _narrow = narrow;
        _card.Width = narrow ? Narrow : Wide;
        // As tall as its tallest step (the chats coming): it stays put.
        _card.MinHeight = narrow ? 0 : 440;
        _title.FontSize = narrow ? 22 : 26;
        _left.Padding = narrow ? new Thickness(26, 26, 26, 8) : new Thickness(44, 40, 12, 32);
        _right.Margin = narrow ? new Thickness(26, 8, 26, 26) : new Thickness(28, 40, 44, 40);
        _right.VerticalAlignment = VerticalAlignment.Center;
        _right.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(_right, narrow ? 0 : 1);
        Grid.SetRow(_right, narrow ? 1 : 0);
        Grid.SetRowSpan(_left, narrow ? 1 : 2);
        Grid.SetRowSpan(_right, narrow ? 1 : 2);
        Grid.SetColumnSpan(_left, narrow ? 2 : 1);
        Grid.SetColumnSpan(_right, narrow ? 2 : 1);
    }

    private void Go(Step step)
    {
        bool sameWords = Guide(step) == Guide(_step) && _body.Child is not null;
        _byNumber = step is Step.Number or Step.Typed || (step == Step.Linked && _byNumber);
        _step = step;
        Fill(sameWords);
    }

    /// <summary>Which of the left sides a step has.</summary>
    private static int Guide(Step step) => step switch
    {
        Step.Waiting or Step.NoCode or Step.Scan => 0,
        Step.Number or Step.Typed => 1,
        Step.Linked => 2,
        _ => 3,
    };

    private void Fill(bool sameWords = false)
    {
        if (!sameWords)
        {
            string title = _step switch
            {
                Step.Linked => Strings.T("Almost there"),
                Step.Chats => Strings.T("Your chats are on their way"),
                _ => Strings.T("Link your WhatsApp"),
            };
            if (title != _title.Text)
            {
                _title.Text = title;
                Motion.TakePlace(_title);
            }
            _lead.Text = _step == Step.Chats
                ? Strings.T("Keep your phone on and online. If you close WinZap in the meantime, it picks up where it left off.") : "";
            _lead.Visibility = _lead.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _body.Child = _step == Step.Chats ? Stages() : _byNumber
                ? Steps(_step == Step.Linked,
                    (Strings.T("Type your number and press *Get a code*"), null),
                    (Strings.T("In WhatsApp on your phone, go to *Linked devices*"), Where()),
                    (Strings.T("Tap *Link a device*, then *Link with phone number instead*"),
                        Under(Strings.T("If WhatsApp sends a notification, just tap it"))),
                    (Strings.T("Type the *code* you see here into your phone"), null))
                : Steps(_step == Step.Linked,
                    (Strings.T("Open *WhatsApp* on your phone"), null),
                    (Strings.T("Go to *Linked devices*"), Where()),
                    (Strings.T("Tap *Link a device* and point your phone at the code"), null));
            _foot.Child = _step switch
            {
                Step.Number or Step.Typed => Other(FluentIcons.Qr, Strings.T("Link with a QR code"), BackToScan),
                Step.Linked => null,
                Step.Chats => Other(null, Strings.T("Log out"), () => LogOutWanted?.Invoke()),
                _ => Other(FluentIcons.Phone, Strings.T("Link with your phone number"), () =>
                {
                    Go(Step.Number);
                    _number?.Focus();
                }),
            };
            if (_step != Step.Linked)
            {
                // Linked, the same steps stay and are ticked off.
                Motion.TakePlace(_body);
            }
        }
        if (_step == Step.Typed)
        {
            // The code itself puts it there.
            return;
        }
        Beside(_step switch
        {
            Step.Waiting => Paper(waiting: true),
            Step.NoCode => NoCode(),
            Step.Scan => Paper(waiting: false),
            Step.Number => Number(),
            Step.Linked => Joined(),
            _ => Chats(),
        });
    }

    /// <summary>What is on the right now: in the very frame what was there
    /// goes, so nothing is ever empty in between.</summary>
    private void Beside(Border what)
    {
        _right.Child = what;
        Motion.TakePlace(_right);
    }

    /// <summary>From the code to type to the number it is for, which is there
    /// still. The code stays good till another is asked for.</summary>
    private void BackToNumber()
    {
        _good.Stop();
        Go(Step.Number);
        _number?.Focus();
    }

    private void BackToScan()
    {
        _good.Stop();
        ScanWanted?.Invoke();
        if (_modules.Length > 0)
        {
            Go(Step.Scan);
        }
        else
        {
            Wait();
        }
    }

    // --- the left -----------------------------------------------------------------

    /// <summary>What to do, one under another; *so* stands out in each. Once
    /// it is <paramref name="done"/>, a tick for each instead of its number.</summary>
    private static StackPanel Steps(bool done, params (string Words, FrameworkElement? Under)[] steps)
    {
        var all = new StackPanel { Margin = new Thickness(0, 30, 0, 0) };
        for (int place = 0; place < steps.Length; place++)
        {
            bool last = place == steps.Length - 1;
            TextBlock number = InfoPieces.Words((place + 1).ToString(CultureInfo.CurrentCulture), 13, strong: true);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            var round = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = Ground, Child = number };
            var mark = new Grid
            {
                Width = 28,
                RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() },
                Children = { round },
            };
            if (done)
            {
                Border tick = Tick(28);
                mark.Children.Add(tick);
                tick.Opacity = 0;
                Ui.Later(place * RowMs, () => Motion.PopIn(tick));
            }
            if (!last)
            {
                Put(mark, new Rectangle
                {
                    Width = 2,
                    RadiusX = 1,
                    RadiusY = 1,
                    Margin = new Thickness(0, 5, 0, 5),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Fill = Theme.Brush("DividerStrokeColorDefaultBrush"),
                }, 1);
            }
            var words = new StackPanel { Padding = new Thickness(0, 3, 0, last ? 0 : 20), Children = { Told(steps[place].Words) } };
            if (steps[place].Under is FrameworkElement under)
            {
                words.Children.Add(under);
            }
            all.Children.Add(Pair(mark, words));
            // Down to the next one's, for the line between the two.
            mark.VerticalAlignment = VerticalAlignment.Stretch;
        }
        return all;
    }

    /// <summary>What a number or a sign lies on: a shade of the accent that
    /// the theme's own text is read on, whatever the accent is.</summary>
    private static Brush Ground => AccentTint.Heat(AccentTint.HeatLevels);

    /// <summary>A mark and what it is about, both from the top down.</summary>
    private static Grid Pair(FrameworkElement mark, FrameworkElement words)
    {
        Grid line = InfoPieces.Columns(14, (mark, false), (words, true));
        line.Padding = new Thickness(0);
        mark.VerticalAlignment = words.VerticalAlignment = VerticalAlignment.Top;
        return line;
    }

    /// <summary>More of a step, smaller, under what it says.</summary>
    private static TextBlock Under(string words)
    {
        TextBlock under = InfoPieces.Words(words, 13, second: true);
        under.TextWrapping = TextWrapping.Wrap;
        under.Margin = new Thickness(0, 2, 0, 0);
        return under;
    }

    /// <summary>Where WhatsApp has its linked devices, with the button to look
    /// for as it is on either phone.</summary>
    private static FlowRow Where()
    {
        return new FlowRow
        {
            Margin = new Thickness(0, 6, 0, 0),
            Children =
            {
                On(Strings.T("On Android, *Menu*"), FluentIcons.Small.MoreVertical),
                On(Strings.T("On iPhone, *Settings*"), FluentIcons.Small.Settings),
            },
        };

        static StackPanel On(string words, string icon) => new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Margin = new Thickness(0, 0, 10, 0),
            Children = { Told(words, 13, second: true), KeyCaps.Cap(FluentIcons.MakeSmall(icon, 14), 24, 4) },
        };
    }

    private static TextBlock Told(string words, double size = 15, bool second = false)
    {
        TextBlock block = InfoPieces.Words("", size, second: second);
        block.TextWrapping = TextWrapping.Wrap;
        string[] parts = words.Split('*');
        for (int part = 0; part < parts.Length; part++)
        {
            block.Inlines.Add(new Run { Text = parts[part], FontWeight = part % 2 == 1 ? FontWeights.SemiBold : FontWeights.Normal });
        }
        AutomationProperties.SetName(block, words.Replace("*", ""));
        return block;
    }

    private static Button Other(string? icon, string word, Action click)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
        Brush? ink = Theme.Brush(icon is null ? "TextFillColorSecondaryBrush" : "AccentTextFillColorPrimaryBrush");
        if (icon is not null)
        {
            content.Children.Add(FluentIcons.Make(icon, 18, ink));
        }
        TextBlock words = InfoPieces.Words(word, 14);
        words.Foreground = ink;
        content.Children.Add(words);
        Button button = InfoPieces.Quiet(content, 36, null, click);
        button.Padding = new Thickness(10, 0, 12, 0);
        button.Margin = new Thickness(-10, 24, 0, 0);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        return button;
    }

    /// <summary>What is done and what is still to come, under how far it is.</summary>
    private StackPanel Stages()
    {
        _bar = new ProgressBar { Height = 6, MinHeight = 6, CornerRadius = new CornerRadius(3), IsIndeterminate = true, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_bar, _title.Text);
        _percent = InfoPieces.Words("", 14, strong: true);
        _percent.MinWidth = 40;
        _percent.HorizontalTextAlignment = TextAlignment.Right;
        Typography.SetNumeralAlignment(_percent, FontNumeralAlignment.Tabular);
        Grid far = InfoPieces.TwoEnds(14, _bar, _percent);
        far.Margin = new Thickness(0, 0, 0, 14);

        var turns = new ProgressRing { Width = 20, Height = 20, MinWidth = 20, MinHeight = 20, IsActive = true };
        var later = new Ellipse { Width = 8, Height = 8, Fill = Theme.Brush("ControlStrongFillColorDefaultBrush") };
        var stages = new StackPanel
        {
            Margin = new Thickness(0, 24, 0, 0),
            Children =
            {
                far,
                Stage(Tick(24), Strings.T("Your phone is linked"), "", out _),
                Stage(turns, Strings.T("Recent chats"), "", out _recentMark),
                Stage(later, Strings.T("Older messages"), Strings.T("These arrive in the background, once your chats are open"), out _),
            },
        };
        return stages;

        static Grid Stage(FrameworkElement mark, string word, string under, out Grid place)
        {
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            mark.VerticalAlignment = VerticalAlignment.Center;
            place = new Grid { Width = 24, Height = 24, Children = { mark } };
            var words = new StackPanel { Children = { InfoPieces.Words(word, 15, second: under.Length > 0) } };
            if (under.Length > 0)
            {
                TextBlock more = InfoPieces.Words(under, 13, second: true);
                more.TextWrapping = TextWrapping.Wrap;
                words.Children.Add(more);
            }
            Grid stage = Pair(place, words);
            stage.Padding = new Thickness(0, 9, 0, 9);
            return stage;
        }
    }

    /// <summary>Done, on a round of the accent.</summary>
    public static Border Tick(double size)
    {
        FrameworkElement sign = FluentIcons.MakeSmall(FluentIcons.Small.Tick, Math.Round(size * 0.58), Theme.Brush("TextOnAccentFillColorPrimaryBrush"));
        sign.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Theme.Brush("AccentFillColorDefaultBrush"),
            Child = sign,
        };
    }

    // --- the code to scan -----------------------------------------------------------

    /// <summary>White in either theme: a camera wants it so.</summary>
    private Border Paper(bool waiting)
    {
        _paper = new Grid { Width = PaperSide, Height = PaperSide };
        if (waiting)
        {
            _paper.Children.Add(Coming());
            _paper.Children.Add(Asking());
        }
        else
        {
            _paper.Children.Add(Code());
        }
        return new Border
        {
            Width = Side,
            Height = Side,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = _paper,
        };
    }

    /// <summary>That a code is being asked for, in the middle of the paper.</summary>
    private static Border Asking()
    {
        FrameworkElement logo = Logo.Make(34);
        logo.HorizontalAlignment = HorizontalAlignment.Center;
        TextBlock words = InfoPieces.Words(Strings.T("Getting a code…"), 13.5, strong: true);
        words.Foreground = new SolidColorBrush(CodeWords);
        AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Polite);
        return new Border
        {
            Padding = new Thickness(22, 18, 22, 16),
            CornerRadius = new CornerRadius(16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new Grid
                    {
                        Width = 64,
                        Height = 64,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children = { new ProgressRing { Width = 64, Height = 64, IsActive = true }, logo },
                    },
                    words,
                },
            },
        };
    }

    /// <summary>Whether a square is in one of a code's three eyes, or in the
    /// white round it, <paramref name="round"/> squares wide.</summary>
    private static bool InEye(int x, int y, int side, int round = 0)
    {
        int edge = Eye + round;
        return (y < edge && (x < edge || x >= side - edge)) || (x < edge && y >= side - edge);
    }

    /// <summary>A code's three eyes, rings with a dot in each; the rest goes
    /// on the same canvas, a square of it one wide.</summary>
    private static Canvas Eyes(int side, Brush ink)
    {
        var drawing = new Canvas { Width = side, Height = side };
        foreach ((int x, int y) in new[] { (0, 0), (side - Eye, 0), (0, side - Eye) })
        {
            Square(x, y, new Rectangle { Width = Eye, Height = Eye, RadiusX = 2.4, RadiusY = 2.4, Stroke = ink, StrokeThickness = 1 });
            Square(x + 2, y + 2, new Rectangle { Width = 3, Height = 3, RadiusX = 0.95, RadiusY = 0.95, Fill = ink });
        }
        return drawing;

        void Square(double x, double y, Rectangle square)
        {
            Canvas.SetLeft(square, x);
            Canvas.SetTop(square, y);
            drawing.Children.Add(square);
        }
    }

    /// <summary>The code, drawn with round ends: what is dark side by side is
    /// one stroke.</summary>
    private Viewbox Code()
    {
        (int size, string modules) = (_size, _modules);
        var ink = new SolidColorBrush(CodeInk);
        Canvas drawing = Eyes(size, ink);
        drawing.Children.Add(Strokes(size, ink, (x, y) => modules[y * size + x] == '1' && !InEye(x, y, size)));
        var code = new Viewbox { Child = drawing };
        AutomationProperties.SetName(code, Strings.T("Pairing code"));
        return code;
    }

    /// <summary>Where a code will be: one as it looks, made up and far too
    /// pale to be read, with a wave going over it from corner to corner.</summary>
    private Viewbox Coming()
    {
        // As large as the last one was, or as WhatsApp's are: the next one's
        // eyes come just where these are.
        int side = _size > 0 ? _size : 61;
        var ink = new SolidColorBrush(CodePale);
        Canvas drawing = Eyes(side, new SolidColorBrush(CodeGrey));
        for (int band = 0; band < WaveBands; band++)
        {
            int mine = band;
            Path strokes = Strokes(side, ink, (x, y) =>
                (x + y) * WaveBands / (2 * side - 1) == mine && !InEye(x, y, side, round: 1) && Scattered(x, y));
            drawing.Children.Add(strokes);
            Motion.Breathe(strokes, 0.35, WaveMs, band * WaveMs / WaveBands);
        }
        var coming = new Viewbox { Child = drawing };
        AutomationProperties.SetAccessibilityView(coming, AccessibilityView.Raw);
        return coming;

        // Not quite half of the squares, evenly, the same ones every time.
        static bool Scattered(int x, int y)
        {
            unchecked
            {
                uint mixed = ((uint)x * 73856093) ^ ((uint)y * 19349663);
                mixed = (mixed ^ (mixed >> 13)) * 1274126177;
                return (mixed ^ (mixed >> 16)) % 100 < 46;
            }
        }
    }

    /// <summary>The squares that are dark, those side by side as one stroke.</summary>
    private static Path Strokes(int side, Brush ink, Func<int, int, bool> dark)
    {
        bool Dark(int x, int y) => x >= 0 && y >= 0 && x < side && y < side && dark(x, y);
        var path = new StringBuilder();
        void Line(double x, double y, double toX, double toY) =>
            path.Append(CultureInfo.InvariantCulture, $"M{x} {y} L{toX} {toY} ");
        for (int line = 0; line < side; line++)
        {
            for (int from = 0, to; from < side; from = to + 1)
            {
                for (to = from; Dark(to + 1, line) && Dark(from, line); to++)
                {
                }
                if (to > from)
                {
                    Line(from + 0.5, line + 0.5, to + 0.5, line + 0.5);
                }
                else if (Dark(from, line) && !Dark(from, line - 1) && !Dark(from, line + 1))
                {
                    // Alone: hardly a stroke, its two ends make a dot.
                    Line(from + 0.49, line + 0.5, from + 0.51, line + 0.5);
                }
            }
            for (int from = 0, to; from < side; from = to + 1)
            {
                for (to = from; Dark(line, to + 1) && Dark(line, from); to++)
                {
                }
                if (to > from)
                {
                    Line(line + 0.5, from + 0.5, line + 0.5, to + 0.5);
                }
            }
        }
        return new Path
        {
            Data = Ui.ShapeOf(path.ToString()),
            Stroke = ink,
            StrokeThickness = 1,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
    }

    private Border NoCode()
    {
        var again = new Button { Content = Strings.T("Try again"), Style = Ui.Res<Style>("AccentButtonStyle"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(20, 6, 20, 7) };
        again.Click += (_, _) =>
        {
            Wait();
            RetryWanted?.Invoke();
        };
        TextBlock title = InfoPieces.Words(Strings.T("Couldn't get a code"), 16, strong: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        TextBlock words = InfoPieces.Words(Strings.T("Check your internet connection. WinZap tries again by itself once you're back online."), 13.5, second: true);
        words.TextWrapping = TextWrapping.Wrap;
        words.HorizontalTextAlignment = TextAlignment.Center;
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Assertive);
        return Soft(new StackPanel
        {
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(28),
            Children = { Round(FluentIcons.WifiOff), title, words, again },
        });
    }

    private static Border Round(string icon)
    {
        FrameworkElement sign = FluentIcons.Make(icon, 28);
        sign.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(28),
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Ground,
            Child = sign,
        };
    }

    private static Border Soft(UIElement child) => new()
    {
        Width = Side,
        MinHeight = Side,
        CornerRadius = new CornerRadius(12),
        Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
        Child = child,
    };

    // --- by our number -----------------------------------------------------------------

    private Border Number()
    {
        _asking = false;
        TextBlock label = InfoPieces.Words(Strings.T("Your phone number"), 16, strong: true);
        TextBlock which = InfoPieces.Words(Strings.T("The one you use WhatsApp with"), 13, second: true);
        _number = new PhoneBox { View = { Margin = new Thickness(0, 16, 0, 0) } };
        // Room for two lines: what is under it stays put when it says more.
        _numberSays = new Grid { Margin = new Thickness(2, 11, 0, 0), MinHeight = 36 };
        _ask = new Button
        {
            Style = Ui.Res<Style>("AccentButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 8, 0, 0),
            Height = 38,
        };
        _ask.Click += (_, _) => AskForCode();
        _number.Entered += AskForCode;
        _number.Changed += SayUsual;
        if (_digits.Length > 0)
        {
            _number.Put(_digits);
        }
        SayUsual();
        return Soft(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(22, 24, 22, 24),
            Children = { label, which, _number.View, _numberSays, _ask },
        });
    }

    private void SayUsual() => Say(FluentIcons.Number, Strings.T("You'll get a code to type on your phone"), trouble: false);

    /// <summary>Under the number, and with it what can be done now.</summary>
    private void Say(string icon, string words, bool trouble)
    {
        if (_numberSays is null || _ask is null || _number is null)
        {
            return;
        }
        Brush? ink = trouble ? InfoPieces.Danger : Theme.Brush("TextFillColorSecondaryBrush");
        TextBlock said = InfoPieces.Words(words, 13);
        said.Foreground = ink;
        said.TextWrapping = TextWrapping.Wrap;
        said.LineHeight = 18;
        AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        Grid line = InfoPieces.Columns(7, (FluentIcons.Make(icon, 16, ink), false), (said, true));
        line.Padding = new Thickness(0);
        line.VerticalAlignment = VerticalAlignment.Top;
        _numberSays.Children.Clear();
        _numberSays.Children.Add(line);

        _number.Trouble = trouble;
        _number.Open = !_asking;
        _ask.IsEnabled = !_asking && _number.Enough;
        _ask.Content = _asking ? new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 9,
            Children =
            {
                new ProgressRing { Width = 16, Height = 16, MinWidth = 16, MinHeight = 16, IsActive = true },
                new TextBlock { Text = Strings.T("Getting a code…") },
            },
        } : Strings.T("Get a code");
    }

    private void AskForCode()
    {
        if (_number is null || _ask is not { IsEnabled: true })
        {
            return;
        }
        if (_number.Number is not { Length: > 0 } number)
        {
            // WhatsApp gives a code for any digits there are.
            Say(FluentIcons.Info, Strings.T("That number doesn't look right for this country. Check it."), trouble: true);
            return;
        }
        _digits = number;
        _asking = true;
        SayUsual();
        NumberGiven?.Invoke(_digits);
    }

    private Border Typed(string code)
    {
        TextBlock whose = InfoPieces.Words(Strings.F($"Code for {Phone.Format("+" + _digits)}"), 14, second: true);
        whose.HorizontalAlignment = HorizontalAlignment.Center;
        var letters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        for (int place = 0; place < code.Length; place++)
        {
            if (place == code.Length / 2)
            {
                letters.Children.Add(InfoPieces.Words("–", 20, second: true));
            }
            TextBlock letter = InfoPieces.Words(code[place].ToString(), 22, strong: true);
            letter.HorizontalAlignment = HorizontalAlignment.Center;
            letters.Children.Add(new Border
            {
                Width = 29,
                Height = 44,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Background = Theme.Brush("ControlFillColorDefaultBrush"),
                BorderBrush = Theme.Brush("ControlStrokeColorDefaultBrush"),
                Child = letter,
            });
        }
        // Letter by letter, as it is typed.
        AutomationProperties.SetName(letters, string.Join(' ', code.ToCharArray()));
        AutomationProperties.SetLiveSetting(letters, AutomationLiveSetting.Polite);

        TextBlock word = InfoPieces.Words(Strings.T("Copy"), 13.5);
        var copy = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 20, 0, 0),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { FluentIcons.Make(FluentIcons.Copy, 16), word } },
        };
        copy.Click += (_, _) =>
        {
            Ui.CopyText(code);
            word.Text = Strings.T("Copied");
            Ui.Later(1500, () => word.Text = Strings.T("Copy"));
        };
        string back = Strings.T("Change number");
        Button change = InfoPieces.Quiet(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { FluentIcons.Make(FluentIcons.Edit, 15, Theme.Brush("TextFillColorSecondaryBrush")), InfoPieces.Words(back, 13, second: true) },
        }, 32, null, BackToNumber);
        change.HorizontalAlignment = HorizontalAlignment.Center;
        change.Margin = new Thickness(0, 8, 0, 0);
        AutomationProperties.SetName(change, back);
        return Soft(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(12, 28, 12, 28),
            Children = { whose, letters, copy, change },
        });
    }

    // --- linked -------------------------------------------------------------------------

    private static Border Joined()
    {
        FrameworkElement icon = FluentIcons.Make(FluentIcons.Phone, 30);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var phone = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(32),
            BorderThickness = new Thickness(1),
            Background = Theme.Brush("ControlFillColorDefaultBrush"),
            BorderBrush = Theme.Brush("ControlStrokeColorDefaultBrush"),
            Child = icon,
        };
        Border tick = Tick(30);
        FrameworkElement logo = Logo.Make(60);
        TextBlock words = InfoPieces.Words(Strings.T("Your phone is linked"), 17, strong: true);
        words.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetLiveSetting(words, AutomationLiveSetting.Assertive);
        Border all = Soft(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 22,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, Children = { phone, tick, logo } },
                words,
            },
        });
        // The two come to each other, and then the tick between them.
        Motion.Turn(phone, -1);
        Motion.Turn(logo, 1);
        tick.Opacity = 0;
        Ui.Later(Motion.Normal, () => Motion.PopIn(tick));
        return all;
    }

    // --- the chats as they come ------------------------------------------------------------

    private Border Chats()
    {
        _rows.Clear();
        var list = new StackPanel { Padding = new Thickness(8, 10, 8, 10) };
        ReadOnlySpan<(double Name, double Line)> grey = [(92, 156), (116, 128), (76, 172), (104, 112), (84, 140)];
        for (int place = 0; place < ShownChats; place++)
        {
            Brush? fill = Theme.Brush("ControlAltFillColorTertiaryBrush");
            Border Bar(double wide, double high) => new() { Width = wide, Height = high, CornerRadius = new CornerRadius(high / 2), HorizontalAlignment = HorizontalAlignment.Left, Background = fill };
            var face = new Ellipse { Width = 40, Height = 40, Fill = fill };
            var words = new StackPanel { Spacing = 9, VerticalAlignment = VerticalAlignment.Center, Children = { Bar(grey[place].Name, 10), Bar(grey[place].Line, 8) } };
            Grid ghost = InfoPieces.Columns(12, (face, false), (words, true));
            ghost.Padding = new Thickness(12, 0, 12, 0);
            var row = new Grid { Height = ChatHeight, Children = { ghost } };
            list.Children.Add(row);
            _rows.Add((row, ghost, false));
        }
        return Soft(list);
    }

    private void Arrive(int place, ChatItem chat)
    {
        (Grid row, FrameworkElement ghost, bool taken) = _rows[place];
        if (taken)
        {
            return;
        }
        _rows[place] = (row, ghost, true);
        chat.LoadAvatar();
        PersonPicture face = Faces.Make(chat.Id, chat.AvatarName, 40, chat.Avatar, chat.IsGroup);
        TextBlock name = InfoPieces.Words(chat.Name, 14, strong: true);
        TextBlock last = InfoPieces.Words(chat.LastText, 13, second: true);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, last } };
        Grid here = InfoPieces.Columns(12, (face, false), (words, true));
        here.Padding = new Thickness(12, 0, 12, 0);
        row.Children.Add(here);
        // Windows' compositor waits out each one's turn: the window has its
        // hands full with the chats just then.
        Motion.Rise(here, place, RowMs);
        Ui.Later(place * RowMs, () => Motion.Fade(ghost, 0, Motion.Fast, Motion.EasyEase));

        // Its picture, or a better name, comes on its own.
        chat.PropertyChanged += Changed;
        _unfollow += () => chat.PropertyChanged -= Changed;

        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            switch (args.PropertyName)
            {
                case nameof(ChatItem.Name):
                    name.Text = chat.Name;
                    Faces.Show(face, chat.Id, chat.AvatarName, chat.Avatar, chat.IsGroup);
                    break;
                case nameof(ChatItem.Avatar) when chat.Avatar is ImageSource picture:
                    Faces.Fill(face, picture);
                    break;
                case nameof(ChatItem.LastText):
                    last.Text = chat.LastText;
                    break;
            }
        }
    }
}
