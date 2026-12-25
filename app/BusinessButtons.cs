using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A business's buttons under its message, as WhatsApp shows them: each a
/// pill the bubble's colour and width, two quick replies side by side,
/// the others one under another; a link's, call's, code's or list's with
/// its mark. Set on a panel under the bubble in its template
/// (local:BusinessButtons.Message); a press goes to the window
/// (<see cref="Pressed"/>), a list's rows open in a menu to pick from.
/// </summary>
public sealed partial class BusinessButtons : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(BusinessButtons), new PropertyMetadata(null, OnMessageChanged));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    /// <summary>A button pressed, or a list's row picked: the message, and
    /// the button's kind ("reply", "url", "call", "copy"), id, words, value
    /// and place.</summary>
    public static event Action<MessageItem, string, string, string, string, uint>? Pressed;

    private static void OnMessageChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Panel panel)
        {
            return;
        }
        panel.Children.Clear();
        if (args.NewValue is not MessageItem message || message.ButtonsJson.Length == 0)
        {
            return;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(message.ButtonsJson);
            Build(panel, message, document.RootElement);
        }
        catch (JsonException)
        {
            // Buttons that can't be read: the message's words still show.
        }
    }

    private static void Build(Panel panel, MessageItem message, JsonElement root)
    {
        var buttons = root.GetProperty("buttons").EnumerateArray().ToList();
        JsonElement? list = root.TryGetProperty("list", out JsonElement found) && found.ValueKind == JsonValueKind.Object ? found : null;
        // Two quick replies sit side by side ("✅ Yes" "❌ No"), as WhatsApp's.
        bool pair = buttons.Count == 2 && buttons.All(button => Text(button, "kind") == "reply");
        if (pair)
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int index = 0; index < 2; index++)
            {
                FrameworkElement pill = Pill(message, buttons[index], list);
                Grid.SetColumn(pill, index);
                row.Children.Add(pill);
            }
            panel.Children.Add(row);
            return;
        }
        foreach (JsonElement button in buttons)
        {
            panel.Children.Add(Pill(message, button, list));
        }
    }

    private static string Text(JsonElement json, string key) =>
        json.TryGetProperty(key, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static FrameworkElement Pill(MessageItem message, JsonElement button, JsonElement? list)
    {
        string kind = Text(button, "kind");
        string id = Text(button, "id");
        string text = Text(button, "text");
        string value = Text(button, "value");
        uint index = button.TryGetProperty("index", out JsonElement place) && place.TryGetUInt32(out uint at) ? at : 0;
        Brush? accent = Theme.Brush("AccentTextFillColorPrimaryBrush");
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        string glyph = kind switch
        {
            "url" => "",
            "call" => "",
            "copy" => "",
            "list" => "",
            _ => "",
        };
        if (glyph.Length > 0)
        {
            content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = accent, VerticalAlignment = VerticalAlignment.Center });
        }
        content.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = accent,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var pill = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(8),
            Background = message.InBubbleBrush,
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
        };
        Cursors.Hand(pill);
        if (kind == "list" && list is JsonElement rows)
        {
            pill.Flyout = ListMenu(message, rows);
        }
        else
        {
            pill.Click += (_, _) => Pressed?.Invoke(message, kind, id, text, value, index);
        }
        return pill;
    }

    /// <summary>A list's rows, by section, to pick one from.</summary>
    private static MenuFlyout ListMenu(MessageItem message, JsonElement list)
    {
        var menu = WindowMenu(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom);
        foreach (JsonElement section in list.GetProperty("sections").EnumerateArray())
        {
            string heading = Text(section, "title");
            if (heading.Length > 0)
            {
                if (menu.Items.Count > 0)
                {
                    menu.Items.Add(new MenuFlyoutSeparator());
                }
                menu.Items.Add(new MenuFlyoutItem { Text = heading, IsEnabled = false });
            }
            foreach (JsonElement row in section.GetProperty("rows").EnumerateArray())
            {
                string id = Text(row, "id");
                string title = Text(row, "title");
                string description = Text(row, "description");
                var item = new MenuFlyoutItem { Text = description.Length > 0 ? $"{title}\n{description}" : title };
                item.Click += (_, _) => Pressed?.Invoke(message, "reply", id, title, "", 0);
                menu.Items.Add(item);
            }
        }
        return menu;
    }
}
