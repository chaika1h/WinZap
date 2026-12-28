using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WinZap;

/// <summary>
/// What waits for its time, day by day: the reminders, the messages that are
/// to go later (<see cref="Agenda"/>). A window of it follows what it lists,
/// whoever changes that: one whose time comes goes from it by itself.
/// </summary>
public sealed partial class MainWindow
{
    private Agenda? _agenda;

    /// <summary>What the window that is open now lists.</summary>
    private Func<List<AgendaRow>>? _agendaRows;

    /// <param name="sent">One of them that goes because it was sent.</param>
    private void SyncAgenda(string sent = "") => _agenda?.Show(_agendaRows!(), sent);

    private void CloseAgenda() => _agenda?.Hide();

    /// <summary>Shows one, until it is closed or something in it is asked for
    /// that has a window of its own; then it is back, unless that says not
    /// to.</summary>
    /// <param name="rows">What it lists; each is told what to do next.</param>
    private async Task ShowAgendaAsync(string title, (Func<FrameworkElement> Face, string Name)? of, (string Icon, string Name, string How) none,
        Func<Action<Func<Task<bool>>>, List<AgendaRow>> rows, (string Name, Func<Task<bool>> Do)? foot = null)
    {
        while (true)
        {
            Func<Task<bool>>? next = null;
            Agenda agenda = null!;
            void Then(Func<Task<bool>> act)
            {
                next = act;
                agenda.Hide();
            }
            agenda = new Agenda(Content.XamlRoot, title, of is { } chat ? (chat.Face(), chat.Name) : null, none,
                foot is { } last ? (last.Name, () => Then(last.Do)) : null);
            _agenda = agenda;
            _agendaRows = () => rows(Then);
            try
            {
                SyncAgenda();
                await agenda.AskAsync();
            }
            finally
            {
                _agenda = null;
                _agendaRows = null;
            }
            if (next is null || !await next())
            {
                return;
            }
        }
    }

    /// <summary>One of what an <see cref="Agenda"/> lists.</summary>
    /// <param name="Face">Whose chat it is of; null where all are of one, and
    /// its time stands in that place.</param>
    /// <param name="Answer">The line answers a message.</param>
    /// <param name="Tools">What can be done with it at once, in the place of
    /// its time under the pointer, and in its menu.</param>
    private sealed record AgendaRow(string Key, DateTime At, Func<FrameworkElement>? Face, string Name, string Line, bool Answer, Action Open,
        (string Icon, string Name, Action Do)[] Tools);

    private sealed class Agenda
    {
        /// <summary>What a ContentDialog keeps clear round its content.</summary>
        private const double Padding = 24;
        private const double Wide = 440, FootHigh = 66, ListHighest = 460, Round = 32;
        /// <summary>From the window's side to where a row is lit.</summary>
        private const double Edge = 10;
        private const double RowHigh = 60, LineHigh = 54, ToolsWide = 74;
        /// <summary>How long what was taken away can be put back.</summary>
        private const int UndoSeconds = 6;

        private sealed class DayPart
        {
            public required DateTime Day;
            public required Fold Whole;
            public required StackPanel Rows;
            public readonly List<(AgendaRow Row, Fold Room, FrameworkElement Moves)> Parts = new();
        }

        private readonly XamlRoot _root;
        private readonly ContentDialog _dialog;
        private readonly StackPanel _all, _days = new();
        private readonly ScrollViewer _scroll;
        private readonly Fold _none;
        private readonly bool _footed;
        private readonly List<DayPart> _parts = new();
        private readonly Border _undo;
        private readonly TextBlock _undoWords;
        private readonly Button _undoButton;
        private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(UndoSeconds) };
        private Action? _putBack;
        private bool _shown;

        /// <param name="of">The chat they are all of.</param>
        /// <param name="none">What is said when there is nothing.</param>
        public Agenda(XamlRoot root, string title, (FrameworkElement Face, string Name)? of, (string Icon, string Name, string How) none,
            (string Name, Action Do)? foot)
        {
            _root = root;
            TextBlock nothing = InfoPieces.Words(none.Name, 14.5, strong: true), how = InfoPieces.Words(none.How, 13, second: true);
            how.TextWrapping = TextWrapping.Wrap;
            how.HorizontalTextAlignment = TextAlignment.Center;
            FrameworkElement sign = FluentIcons.Make(none.Icon, 32, Theme.Brush("TextFillColorSecondaryBrush"));
            nothing.HorizontalAlignment = how.HorizontalAlignment = sign.HorizontalAlignment = HorizontalAlignment.Center;
            nothing.Margin = new Thickness(0, 14, 0, 4);
            _none = new Fold(new StackPanel { Margin = new Thickness(40, 26, 40, 44), Children = { sign, nothing, how } });

            _scroll = new ScrollViewer
            {
                Content = new StackPanel { Padding = new Thickness(Edge, 0, Edge, 12), Children = { _days, _none.Room } },
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };

            _undoWords = InfoPieces.Words("", 13);
            TextBlock back = InfoPieces.Words(Strings.T("Undo"), 13, strong: true);
            back.Foreground = Theme.Brush("AccentTextFillColorPrimaryBrush");
            Button undo = _undoButton = InfoPieces.Quiet(back, 30, null, PutBack);
            undo.Padding = new Thickness(10, 0, 10, 0);
            AutomationProperties.SetName(undo, back.Text);
            AutomationProperties.SetLiveSetting(_undoWords, AutomationLiveSetting.Polite);
            _undo = new Border
            {
                Height = 40,
                CornerRadius = new CornerRadius(20),
                Padding = new Thickness(18, 0, 6, 0),
                Margin = new Thickness(0, 0, 0, 12),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = Theme.Brush("SolidBackgroundFillColorQuarternaryBrush"),
                BorderBrush = Theme.Brush("SurfaceStrokeColorFlyoutBrush"),
                BorderThickness = new Thickness(1),
                Child = InfoPieces.TwoEnds(8, _undoWords, undo),
                Visibility = Visibility.Collapsed,
            };
            _undoTimer.Tick += (_, _) => LetGo();
            _undo.PointerEntered += (_, _) => _undoTimer.Stop();
            _undo.PointerExited += (_, _) =>
            {
                if (_undo.Visibility == Visibility.Visible)
                {
                    _undoTimer.Start();
                }
            };

            _all = new StackPanel
            {
                Margin = new Thickness(-Padding),
                Children = { HeadedDialog.Head(title, of, Hide), new Grid { Children = { _scroll, _undo } } },
            };
            if (foot is { } last)
            {
                _footed = true;
                var button = new Button { Content = last.Name, Height = 34, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Cursors.Hand(button);
                button.Click += (_, _) => last.Do();
                _all.Children.Add(new Border
                {
                    Height = FootHigh,
                    Padding = new Thickness(HeadedDialog.Side, 0, HeadedDialog.Side, 0),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
                    Background = Theme.Brush("SolidBackgroundFillColorBaseBrush"),
                    CornerRadius = new CornerRadius(0, 0, 7, 7),
                    Child = button,
                });
            }
            _dialog = new ContentDialog { XamlRoot = root, RequestedTheme = Theme.Current, Content = _all };
            _dialog.Resources["ContentDialogMaxWidth"] = Wide + 2;
            _dialog.Resources["ContentDialogTitleMargin"] = new Thickness(0);
            AutomationProperties.SetName(_dialog, title);
        }

        public void Hide() => _dialog.Hide();

        public async Task AskAsync()
        {
            void Resized(XamlRoot root, XamlRootChangedEventArgs args) => Fit();
            Fit();
            _root.Changed += Resized;
            try
            {
                await HeadedDialog.AskAsync(_dialog);
            }
            finally
            {
                _root.Changed -= Resized;
                _undoTimer.Stop();
            }
        }

        private void Fit()
        {
            _all.Width = Math.Clamp(_root.Size.Width - Round, 320, Wide);
            _scroll.MaxHeight = Math.Max(120, Math.Min(ListHighest, _root.Size.Height - Round - HeadedDialog.HeadHigh - (_footed ? FootHigh : 0)));
        }

        /// <summary>Something is said in it for a moment: what is under it, in
        /// the window, is out of reach.</summary>
        public void Say(string words) => Offer(words, null);

        /// <summary>Something was taken away: it can be put back for a moment.</summary>
        public void Offer(string words, Action? putBack)
        {
            _putBack = putBack;
            _undoButton.Visibility = putBack is null ? Visibility.Collapsed : Visibility.Visible;
            _undo.Padding = new Thickness(18, 0, putBack is null ? 18 : 6, 0);
            _undoWords.Text = words;
            _undoTimer.Stop();
            _undoTimer.Start();
            if (_undo.Visibility == Visibility.Collapsed || Motion.Leaving(_undo))
            {
                Motion.Cancel(_undo);
                _undo.Visibility = Visibility.Visible;
                Motion.SlideUp(_undo);
            }
        }

        private void PutBack()
        {
            Action? back = _putBack;
            LetGo();
            back?.Invoke();
        }

        private void LetGo()
        {
            _undoTimer.Stop();
            _putBack = null;
            Motion.Leave(_undo);
        }

        /// <summary>What there is now: those that are no more close up, and
        /// room is made for the new.</summary>
        /// <param name="sent">One that goes because it was sent: off to the
        /// side, as if on its way.</param>
        public void Show(List<AgendaRow> rows, string sent = "")
        {
            bool first = !_shown;
            _shown = true;
            foreach (DayPart part in _parts.ToList())
            {
                List<(AgendaRow Row, Fold Room, FrameworkElement Moves)> gone = part.Parts
                    .Where(one => !rows.Exists(row => Same(row, one.Row))).ToList();
                foreach ((AgendaRow row, _, FrameworkElement moves) in gone)
                {
                    if (row.Key == sent && Motion.Enabled)
                    {
                        Away(moves);
                    }
                }
                if (gone.Count == part.Parts.Count)
                {
                    // The day's name with the last of it.
                    _parts.Remove(part);
                    part.Whole.Close(gone: () => _days.Children.Remove(part.Whole.Room));
                    continue;
                }
                foreach ((AgendaRow, Fold, FrameworkElement) one in gone)
                {
                    part.Parts.Remove(one);
                    one.Item2.Close(gone: () => part.Rows.Children.Remove(one.Item2.Room));
                }
            }
            int order = 0;
            foreach (AgendaRow row in rows.OrderBy(row => row.At))
            {
                DayPart? part = _parts.Find(part => part.Day == row.At.Date);
                bool newDay = part is null;
                part ??= NewDay(row.At.Date);
                if (part.Parts.Exists(one => Same(one.Row, row)))
                {
                    continue;
                }
                (Fold room, FrameworkElement made) = Make(row);
                int at = part.Parts.FindIndex(one => one.Row.At > row.At);
                // Those on their way out are among them still.
                part.Rows.Children.Insert(at < 0 ? part.Rows.Children.Count : part.Rows.Children.IndexOf(part.Parts[at].Room.Room), room.Room);
                part.Parts.Insert(at < 0 ? part.Parts.Count : at, (row, room, made));
                room.Open(atOnce: first || newDay);
                if (newDay)
                {
                    part.Whole.Open(atOnce: first);
                }
                if (first)
                {
                    int behind = order++;
                    made.Loaded += (_, _) => Motion.Rise(made, behind);
                }
            }
            if (rows.Count == 0)
            {
                _none.Open(atOnce: first);
            }
            else
            {
                _none.Close(atOnce: first);
            }
        }

        private static bool Same(AgendaRow one, AgendaRow other) =>
            one.Key == other.Key && one.At == other.At && one.Line == other.Line && one.Name == other.Name;

        private DayPart NewDay(DateTime day)
        {
            TextBlock name = InfoPieces.Words(DayPick.Said(day), 12.5, second: true, strong: true);
            name.Margin = new Thickness(HeadedDialog.Side - Edge, 8, 0, 6);
            AutomationProperties.SetHeadingLevel(name, AutomationHeadingLevel.Level2);
            var rows = new StackPanel();
            var part = new DayPart { Day = day, Rows = rows, Whole = new Fold(new StackPanel { Children = { name, rows } }) };
            int at = _parts.FindIndex(one => one.Day > day);
            _days.Children.Insert(at < 0 ? _days.Children.Count : _days.Children.IndexOf(_parts[at].Whole.Room), part.Whole.Room);
            _parts.Insert(at < 0 ? _parts.Count : at, part);
            return part;
        }

        private static (Fold Room, FrameworkElement Moves) Make(AgendaRow row)
        {
            string time = row.At.ToString("t");
            TextBlock line = InfoPieces.Words(row.Line, row.Face is null ? 14 : 13, second: row.Face is not null);
            FrameworkElement said = line;
            if (row.Answer)
            {
                Grid answer = InfoPieces.Columns(5, (FluentIcons.Make(FluentIcons.Reply, 14, Theme.Brush("TextFillColorSecondaryBrush")), false), (line, true));
                answer.Padding = new Thickness(0);
                said = answer;
            }
            Grid inside;
            FrameworkElement place;
            if (row.Face is null)
            {
                TextBlock hour = InfoPieces.Words(time, 14.5, strong: true);
                hour.MinWidth = 48;
                line.TextWrapping = TextWrapping.Wrap;
                line.MaxLines = 2;
                // Room that is there anyway: the words don't wrap another way
                // as the buttons come.
                place = new Grid { Width = ToolsWide };
                inside = InfoPieces.Columns(12, (hour, false), (said, true), (place, false));
                inside.MinHeight = LineHigh;
            }
            else
            {
                place = InfoPieces.Words(time, 13.5, second: true);
                inside = InfoPieces.Person(row.Face(), InfoPieces.Words(row.Name, 14.5), said, place);
                inside.MinHeight = RowHigh;
            }
            inside.Padding = new Thickness(HeadedDialog.Side - Edge, 6, HeadedDialog.Side - Edge, 6);
            RowTools.Give(inside, place, () =>
            {
                var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, -4, 0) };
                foreach ((string icon, string name, Action act) in row.Tools)
                {
                    tools.Children.Add(InfoPieces.Tool(icon, name, act, width: 34, height: 34, size: 18));
                }
                return tools;
            });
            Button button = InfoPieces.Row(inside, double.NaN, row.Open);
            button.CornerRadius = new CornerRadius(8);
            AutomationProperties.SetName(button, row.Name.Length > 0 ? $"{row.Name}, {time}, {row.Line}" : $"{time}, {row.Line}");
            // The same by the keyboard, or a long press.
            button.ContextRequested += (_, args) =>
            {
                args.Handled = true;
                MenuFlyout menu = WindowMenu();
                foreach ((string icon, string name, Action act) in row.Tools)
                {
                    var item = new MenuFlyoutItem { Text = name, Icon = FluentIcons.ForMenu(icon) };
                    item.Click += (_, _) => act();
                    menu.Items.Add(item);
                }
                menu.ShowAt(button);
            };
            var holder = new Grid { Children = { button } };
            return (new Fold(holder), button);
        }

        /// <summary>Off to the side, faster and faster, as its room closes.</summary>
        private static void Away(FrameworkElement row)
        {
            var move = new TranslateTransform();
            row.RenderTransform = move;
            var storyboard = new Storyboard();
            storyboard.Children.Add(Motion.Tween(move, "X", 0, 80, Motion.Normal, Motion.AccelerateMin));
            Motion.Play(row, storyboard);
        }
    }
}
