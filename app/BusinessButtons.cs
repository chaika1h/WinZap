using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A business's buttons under its message, as WhatsApp shows them: each a
/// pill the bubble's colour and width, two quick replies side by side,
/// the others one under another; a link's, call's, code's or list's with
/// its mark. One only the phone can answer says so. Set on a panel under the
/// bubble in its template (local:BusinessButtons.Message); a press goes to the
/// window (<see cref="Pressed"/>), a list's rows open in a menu to pick from.
/// </summary>
public sealed partial class BusinessButtons : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(BusinessButtons), new PropertyMetadata(null, OnMessageChanged));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    /// <summary>A button pressed, or a list's row picked: the message, the
    /// button, and the card it is on (none, under the message itself).</summary>
    internal static event Action<MessageItem, BusinessButton, uint?>? Pressed;

    private static void OnMessageChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Panel panel)
        {
            return;
        }
        panel.Children.Clear();
        if (args.NewValue is not MessageItem message)
        {
            return;
        }
        List<BusinessButton> buttons = message.Business.Buttons;
        if (message.Business.Product is ProductPart product)
        {
            // Its shop's page, when it has one; and a question about it, which
            // answers this message.
            buttons = [.. buttons];
            if (product.Url.Length > 0)
            {
                buttons.Add(new BusinessButton("url", "", Strings.T("See it on the website"), product.Url));
            }
            buttons.Add(new BusinessButton("ask", "", Strings.T("Ask about it")));
        }
        // Two quick replies sit side by side ("✅ Yes" "❌ No"), as WhatsApp's.
        if (buttons.Count == 2 && buttons.TrueForAll(button => button.Kind == "reply"))
        {
            var row = new Grid { ColumnSpacing = 4 };
            for (int index = 0; index < 2; index++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                FrameworkElement pill = Pill(message, buttons[index]);
                Grid.SetColumn(pill, index);
                row.Children.Add(pill);
            }
            panel.Children.Add(row);
            return;
        }
        foreach (BusinessButton button in buttons)
        {
            panel.Children.Add(Pill(message, button));
        }
    }

    /// <summary>What stands on a button: its mark and its words.</summary>
    private static StackPanel Face(BusinessButton button, Brush? ink, double size)
    {
        string? icon = button.Kind switch
        {
            "url" => FluentIcons.Outside,
            "call" => FluentIcons.Call,
            "copy" => FluentIcons.Copy,
            "phone" => FluentIcons.Phone,
            "reply" or "ask" => FluentIcons.Reply,
            _ => null,
        };
        var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon is not null)
        {
            face.Children.Add(FluentIcons.Make(icon, size + 2, ink));
        }
        else if (button.Kind == "list")
        {
            face.Children.Add(new FontIcon { Glyph = "\uE8FD", FontSize = size, Foreground = ink, VerticalAlignment = VerticalAlignment.Center });
        }
        face.Children.Add(new TextBlock
        {
            Text = Words(button),
            FontSize = size,
            Foreground = ink,
            FontWeight = button.Kind == "phone" ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return face;
    }

    private static string Words(BusinessButton button) => button switch
    {
        { Kind: "phone", Value: "form" } => Strings.T("Fill in the form on your phone"),
        { Kind: "phone", Value: "pay", Sum: Money sum } => Strings.F($"Pay {sum} on your phone"),
        { Kind: "phone", Value: "pay" } => Strings.T("Pay on your phone"),
        { Kind: "phone", Value: "catalog" } => Strings.T("See the products on your phone"),
        { Kind: "phone" } => Strings.T("Open it on your phone"),
        _ => button.Text,
    };

    private static FrameworkElement Pill(MessageItem message, BusinessButton button)
    {
        if (button.Kind == "phone")
        {
            // Only says where it is: there is nothing to press here.
            var said = new Border
            {
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(8),
                Background = message.InBubbleBrush,
                BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                Child = Face(button, Theme.Brush("TextFillColorSecondaryBrush"), 14),
            };
            if (button.Text.Length > 0)
            {
                ToolTipService.SetToolTip(said, button.Text);
            }
            return said;
        }
        var pill = new Button
        {
            Content = Face(button, Theme.Brush("AccentTextFillColorPrimaryBrush"), 14),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(8),
            Background = message.InBubbleBrush,
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
        };
        return Wired(pill, message, button, null);
    }

    /// <summary>One along the foot of a card, as wide as it, a line over it.</summary>
    internal static FrameworkElement Row(MessageItem message, BusinessButton button, uint card)
    {
        FrameworkElement inside;
        if (button.Kind == "phone")
        {
            inside = Face(button, Theme.Brush("TextFillColorSecondaryBrush"), 13);
        }
        else
        {
            Button row = PanelTab.Quiet(Face(button, Theme.Brush("AccentTextFillColorPrimaryBrush"), 13), 38, 0);
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment = HorizontalAlignment.Center;
            row.Padding = new Thickness(10, 0, 10, 0);
            inside = Wired(row, message, button, card);
        }
        return new Border
        {
            Height = 39,
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = Theme.Brush("DividerStrokeColorDefaultBrush"),
            Child = inside,
        };
    }

    private static Button Wired(Button button, MessageItem message, BusinessButton of, uint? card)
    {
        AutomationProperties.SetName(button, of.Text);
        Cursors.Hand(button);
        if (of.Kind == "list")
        {
            button.Flyout = ListMenu(message);
        }
        else
        {
            button.Click += (_, _) => Pressed?.Invoke(message, of, card);
        }
        return button;
    }

    /// <summary>A list's rows, by section, to pick one from.</summary>
    private static MenuFlyout ListMenu(MessageItem message)
    {
        var menu = WindowMenu(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom);
        foreach (PickSection section in message.Business.Sections)
        {
            if (section.Title.Length > 0)
            {
                if (menu.Items.Count > 0)
                {
                    menu.Items.Add(new MenuFlyoutSeparator());
                }
                menu.Items.Add(new MenuFlyoutItem { Text = section.Title, IsEnabled = false });
            }
            for (int index = 0; index < section.Rows.Count; index++)
            {
                BusinessButton row = section.Rows[index];
                string about = section.About[index];
                var item = new MenuFlyoutItem { Text = about.Length > 0 ? $"{row.Text}\n{about}" : row.Text };
                item.Click += (_, _) => Pressed?.Invoke(message, row, null);
                menu.Items.Add(item);
            }
        }
        return menu;
    }
}
