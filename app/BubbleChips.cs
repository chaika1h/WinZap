using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WinZap;

/// <summary>
/// The reactions to a message and the answers to it, at the foot of its
/// bubble beside the time: the emoji with how many, and the faces of who
/// answered with how many answers. Set on a panel of the bubble's template
/// (local:BubbleChips.Message), which stays empty for most messages. A click
/// is known by their tags (MainWindow.Sections.cs): who reacted, the thread.
/// </summary>
public sealed partial class BubbleChips : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(BubbleChips),
        new PropertyMetadata(null, (element, args) => Fill(element, args.NewValue as MessageItem)));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    /// <summary>What they lie on: a bubble, unless it is "picture" (a photo
    /// with no words under it) or "chat" (beside a sticker, on the wallpaper).</summary>
    public static readonly DependencyProperty PlaceProperty = DependencyProperty.RegisterAttached(
        "Place", typeof(string), typeof(BubbleChips), new PropertyMetadata(""));

    public static string GetPlace(DependencyObject element) => (string)element.GetValue(PlaceProperty);

    public static void SetPlace(DependencyObject element, string value) => element.SetValue(PlaceProperty, value);

    private static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(object), typeof(BubbleChips), new PropertyMetadata(null));

    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
        "Hooked", typeof(object), typeof(BubbleChips), new PropertyMetadata(null));

    /// <summary>Somebody's picture, this large: the window knows them.</summary>
    internal static Func<Replier, double, PersonPicture>? Face { get; set; }

    private static Chips? Of(Panel panel) => panel.GetValue(ShownProperty) as Chips;

    private static void Fill(DependencyObject element, MessageItem? message)
    {
        if (element is not Panel panel)
        {
            return;
        }
        Of(panel)?.LetGo();
        Chips? chips = message is null ? null : new Chips(panel, message);
        panel.SetValue(ShownProperty, chips);
        if (chips is null)
        {
            return;
        }
        chips.Follow();
        if (panel.GetValue(HookedProperty) is true)
        {
            return;
        }
        panel.SetValue(HookedProperty, true);
        // Only while on screen: a bubble let go of stops listening.
        panel.Loaded += (_, _) => Of(panel)?.Follow();
        panel.Unloaded += (_, _) =>
        {
            // Not of a row put back at once, which can hear of it late.
            if (!panel.IsLoaded)
            {
                Of(panel)?.LetGo();
            }
        };
    }

    private const double Tall = 22;

    // Under them on others' bubbles, and on a pale one of ours; and on a deep one.
    private static readonly SolidColorBrush Ground = Theme.Paired(ColorHelper.FromArgb(0x0F, 0, 0, 0), ColorHelper.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush OnPale = new(ColorHelper.FromArgb(0x14, 0, 0, 0));
    private static readonly SolidColorBrush OnDeep = new(ColorHelper.FromArgb(0x2B, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush OnPhoto = new(ColorHelper.FromArgb(0x8C, 0, 0, 0));
    private static readonly SolidColorBrush PhotoEdge = new(ColorHelper.FromArgb(0x8C, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush White = new(Colors.White);
    private static readonly SolidColorBrush Clear = new(Colors.Transparent);

    /// <summary>One message's, for as long as its panel shows it.</summary>
    private sealed class Chips(Panel panel, MessageItem message)
    {
        private bool _following;
        private string _place = "";

        public void Follow()
        {
            if (_following)
            {
                return;
            }
            _following = true;
            _place = GetPlace(panel);
            message.PropertyChanged += Changed;
            Make();
        }

        public void LetGo()
        {
            if (!_following)
            {
                return;
            }
            _following = false;
            message.PropertyChanged -= Changed;
            panel.Children.Clear();
        }

        private void Changed(object? sender, PropertyChangedEventArgs change)
        {
            switch (change.PropertyName)
            {
                case nameof(MessageItem.ReactionsText):
                    // Said again with every page of the chat that comes.
                    if (_given == What)
                    {
                        break;
                    }
                    Make();
                    if (panel.IsLoaded && panel.Children.Count > 0 && panel.Children[0] is Border { Tag: "reactions" } pill)
                    {
                        Motion.PopIn(pill);
                    }
                    break;
                // Told of when the theme or the bubbles' colour changes.
                case nameof(MessageItem.RepliesText) or nameof(MessageItem.BubbleTextBrush):
                    Make();
                    break;
            }
        }

        /// <summary>The reactions as they are shown now.</summary>
        private string _given = "";

        private string What => message.ReactionsText + message.MyReaction;

        private bool OnPicture => _place == "picture";
        private bool OnChat => _place == "chat";

        private void Make()
        {
            _given = What;
            panel.Children.Clear();
            // A photo with no words has them on it, any other under it.
            if (OnChat || message.TimeOnPicture == OnPicture)
            {
                if (message.Reactions.Count > 0)
                {
                    panel.Children.Add(Given());
                }
                if (message.Replies > 0)
                {
                    panel.Children.Add(Answers());
                }
            }
            // Empty, no gap either where parts stand apart.
            panel.Visibility = panel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private Border Given()
        {
            var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            words.Children.Add(new TextBlock { Text = message.ReactionEmoji, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            (Brush? ground, Brush? edge, Brush? ink) = Colours(mine: message.MyReaction is { Length: > 0 });
            if (message.Reactions.Count > 1)
            {
                words.Children.Add(Words(message.Reactions.Count.ToString(System.Globalization.CultureInfo.CurrentCulture), ink));
            }
            Border pill = Pill("reactions", words, ground, edge, new Thickness(7, 0, 7, 0));
            AutomationProperties.SetName(pill, Strings.T("Reactions") + " " + message.ReactionsText);
            ToolTipService.SetToolTip(pill, message.ReactionNames);
            return pill;
        }

        private Border Answers()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (Face is not null && message.Repliers.Count > 0)
            {
                var faces = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (Replier who in message.Repliers)
                {
                    PersonPicture face = Face(who, 16);
                    face.VerticalAlignment = VerticalAlignment.Center;
                    face.IsHitTestVisible = false;
                    // Each a little over the one before.
                    face.Margin = new Thickness(faces.Children.Count > 0 ? -4 : 0, 0, 0, 0);
                    faces.Children.Add(face);
                }
                row.Children.Add(faces);
            }
            bool own = message.FromMe && !OnChat;
            row.Children.Add(Words(message.RepliesText, OnPicture ? White : own ? message.BubbleTextBrush : message.AccentTextBrush));
            (Brush? ground, Brush? edge) = OnPicture ? (OnPhoto, Clear)
                : OnChat ? (Theme.Brush("SolidBackgroundFillColorTertiaryBrush"), Theme.Brush("CardStrokeColorDefaultBrush"))
                : own ? (MessageItem.OwnIsDeep ? OnDeep : OnPale, Clear)
                : ((Brush?)Ground, Clear);
            Border pill = Pill("replies", row, ground, edge, new Thickness(message.Repliers.Count > 0 ? 3 : 8, 0, 9, 0));
            AutomationProperties.SetName(pill, message.RepliesText);
            ToolTipService.SetToolTip(pill, Strings.T("View thread") + (message.ReplierNames.Length > 0 ? "\n" + message.ReplierNames : ""));
            return pill;
        }

        /// <summary>The reactions': an emoji is hard to see on a deep bubble
        /// of ours (a red heart on a red one), so there they lie on its colour
        /// made pale. Ours among them has an edge, or the chat's colour.</summary>
        private (Brush? Ground, Brush? Edge, Brush? Ink) Colours(bool mine)
        {
            Brush? ink = Theme.Brush("TextFillColorPrimaryBrush");
            Color? accent = (message.AccentFillBrush as SolidColorBrush)?.Color;
            if (OnPicture)
            {
                return (OnPhoto, mine ? PhotoEdge : Clear, White);
            }
            if (OnChat)
            {
                return (Theme.Brush("SolidBackgroundFillColorTertiaryBrush"),
                    mine && accent is Color ring ? new SolidColorBrush(ring) : Theme.Brush("CardStrokeColorDefaultBrush"), ink);
            }
            if (!message.FromMe)
            {
                return (mine && accent is Color tint ? new SolidColorBrush(Faint(tint, 0x33)) : Ground, Clear, ink);
            }
            if (!MessageItem.OwnIsDeep || (MessageItem.OwnBubbleBrush as SolidColorBrush)?.Color is not Color own)
            {
                return (OnPale, mine && accent is Color edge ? new SolidColorBrush(Faint(edge, 0x99)) : Clear, message.BubbleTextBrush);
            }
            Color pale = Accent.Mix(Colors.White, own, Theme.Current == ElementTheme.Light ? 0.14 : 0.26);
            return (new SolidColorBrush(pale), mine ? new SolidColorBrush(Accent.Mix(pale, own, 0.5)) : Clear,
                new SolidColorBrush(ColorHelper.FromArgb(0xE4, 0, 0, 0)));
        }

        private static Color Faint(Color colour, byte alpha) => ColorHelper.FromArgb(alpha, colour.R, colour.G, colour.B);

        private static TextBlock Words(string text, Brush? ink) => new()
        {
            Text = text,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ink,
            VerticalAlignment = VerticalAlignment.Center,
        };

        private static Border Pill(string tag, UIElement child, Brush? ground, Brush? edge, Thickness padding)
        {
            var lit = new Border
            {
                Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
                CornerRadius = new CornerRadius(Tall / 2),
                Opacity = 0,
                IsHitTestVisible = false,
            };
            var inside = new Grid();
            inside.Children.Add(lit);
            inside.Children.Add(new Border { Padding = padding, Child = child });
            var pill = new Border
            {
                Height = Tall,
                CornerRadius = new CornerRadius(Tall / 2),
                Background = ground,
                BorderBrush = edge,
                BorderThickness = new Thickness(1),
                Child = inside,
                Tag = tag,
            };
            pill.PointerEntered += (_, _) => lit.Opacity = 1;
            pill.PointerExited += (_, _) => lit.Opacity = 0;
            pill.PointerCanceled += (_, _) => lit.Opacity = 0;
            return pill;
        }
    }
}
