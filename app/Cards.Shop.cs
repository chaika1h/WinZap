using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A shop's cards: a product with its picture and price, an order whose lines
/// come when it is opened, and what only the phone opens (a payment, a
/// catalog, a message WinZap doesn't know), said so instead of left out.
/// </summary>
public sealed partial class Cards
{
    /// <summary>How wide these cards are.</summary>
    internal const double ProductWide = 312, ShopWide = 330;

    private static readonly SolidColorBrush Agreed = Theme.Paired(
        Windows.UI.Color.FromArgb(0xFF, 0x1A, 0x6A, 0x35), Windows.UI.Color.FromArgb(0xFF, 0xA5, 0xE6, 0xB8));

    private static TextBlock Said(string text, double size, Brush? ink, bool strong = false, bool wrap = false)
    {
        TextBlock words = InfoPieces.Words(text, size, strong: strong);
        words.Foreground = ink;
        words.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        return words;
    }

    /// <summary>What it is, in a square of its own colour.</summary>
    private static Border Tile(MessageItem message, string icon) => new()
    {
        Width = 44,
        Height = 44,
        CornerRadius = new CornerRadius(8),
        VerticalAlignment = VerticalAlignment.Top,
        Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
        Child = FluentIcons.Make(icon, 22, message.FromMe ? MessageItem.OwnText : ChatAccent.Text),
    };

    // --- a product -----------------------------------------------------------------

    /// <summary>Its picture (and how many more the shop has), its name and
    /// price, what is said of it, folded when long; its buttons are under the
    /// bubble (BusinessButtons).</summary>
    private static FrameworkElement ProductCard(MessageItem message, ProductPart product)
    {
        var card = new StackPanel { Width = ProductWide };
        if (message.ShopThumb.Length > 0 || message.HasShopFile)
        {
            var picture = new ShopPicture(message, message.Id, video: false, message.ShopThumb, message.MediaPath, 210, new CornerRadius(6));
            if (product.Pictures > 1)
            {
                var white = new SolidColorBrush(Microsoft.UI.Colors.White);
                TextBlock many = Said(product.Pictures.ToString(System.Globalization.CultureInfo.CurrentCulture), 12, white);
                picture.View.Children.Add(new Border
                {
                    Margin = new Thickness(8),
                    Padding = new Thickness(8, 1, 8, 2),
                    CornerRadius = new CornerRadius(9),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x8C, 0, 0, 0)),
                    IsHitTestVisible = false,
                    Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { FluentIcons.Make(FluentIcons.Images, 13, white), many } },
                });
            }
            AutomationProperties.SetName(picture.View, product.Title);
            card.Children.Add(picture.View);
        }
        var words = new StackPanel { Margin = new Thickness(6, 8, 6, 0) };
        card.Children.Add(words);
        if (product.Title.Length > 0)
        {
            words.Children.Add(Said(product.Title, 14, Words(message), strong: product.Price is null, wrap: true));
        }
        if ((product.Sale ?? product.Price) is Money price)
        {
            var prices = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 3, 0, 0), Children = { Said(price.ToString(), 16, Words(message), strong: true) } };
            if (product.Sale is not null && product.Price is not null)
            {
                TextBlock was = Said(product.Price.ToString(), 13, Subtle(message));
                was.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
                prices.Children.Add(was);
            }
            words.Children.Add(prices);
        }
        if (product.About.Length > 0)
        {
            TextBlock about = Said(product.About, 13, Subtle(message), wrap: true);
            about.Margin = new Thickness(0, 4, 0, 0);
            about.MaxLines = 2;
            words.Children.Add(about);
            TextBlock more = Said(Strings.T("Show more"), 13, message.FromMe ? MessageItem.OwnText : ChatAccent.Text, strong: true);
            Button fold = InfoPieces.Quiet(more, 26, null, () =>
            {
                bool open = about.MaxLines == 0;
                about.MaxLines = open ? 2 : 0;
                more.Text = Strings.T(open ? "Show more" : "Show less");
            });
            fold.Padding = new Thickness(6, 0, 6, 0);
            fold.Margin = new Thickness(-6, 2, 0, 0);
            fold.HorizontalAlignment = HorizontalAlignment.Left;
            fold.Visibility = Visibility.Collapsed;
            // Only when two lines don't hold it, which is known once it is laid out.
            about.IsTextTrimmedChanged += (_, _) =>
            {
                if (about.IsTextTrimmed)
                {
                    fold.Visibility = Visibility.Visible;
                }
            };
            words.Children.Add(fold);
        }
        if (product.Note.Length > 0)
        {
            TextBlock note = Said(product.Note, 15, Words(message), wrap: true);
            note.Margin = new Thickness(0, 8, 0, 0);
            words.Children.Add(note);
        }
        return card;
    }

    // --- what only the phone opens ---------------------------------------------------

    private static FrameworkElement PhoneCard(MessageItem message, PhonePart part)
    {
        (string icon, string title, string why) = part.What switch
        {
            "request" => (FluentIcons.Payment, Strings.T("Payment request"), message.FromMe ? Strings.T("You can see it on your phone") : Strings.T("You can pay on your phone")),
            "payment" => (FluentIcons.Payment, Strings.T("Payment"), Strings.T("You can see it on your phone")),
            "invite" => (FluentIcons.Payment, Strings.T("Payment invitation"), Strings.T("You can open it on your phone")),
            "invoice" => (FluentIcons.Receipt, Strings.T("Invoice"), Strings.T("You can open it on your phone")),
            "catalog" => (FluentIcons.Shop, part.Title.Length > 0 ? part.Title : Strings.T("Catalog"), Strings.T("You can browse it on your phone")),
            "form" => (FluentIcons.FormDone, Strings.T("Form sent"), ""),
            "stickers" => (FluentIcons.Sticker, part.Title.Length > 0 ? part.Title : Strings.T("Sticker pack"), Strings.T("Sticker pack. You can add it on your phone")),
            "channel" => (FluentIcons.Megaphone, part.Title.Length > 0 ? part.Title : Strings.T("Channel invitation"), Strings.T("Channel invitation. You can open it on your phone")),
            _ => (FluentIcons.Phone, Strings.T("This message can't be shown here"), Strings.T("You can open it on your phone")),
        };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Said(title, 14, Words(message), strong: true, wrap: true) } };
        if (why.Length > 0)
        {
            words.Children.Add(Said(why, 13, Subtle(message), wrap: true));
        }
        Grid line = part.Sum is Money sum
            ? InfoPieces.Columns(12, (Tile(message, icon), false), (words, true), (Said(sum.ToString(), 15, Words(message), strong: true), false))
            : InfoPieces.Columns(12, (Tile(message, icon), false), (words, true));
        line.Padding = new Thickness(0, 2, 0, 2);
        var card = new StackPanel { MaxWidth = ShopWide, Spacing = 6, Children = { line } };
        if (part.Note.Length > 0)
        {
            card.Children.Add(Said(part.Note, 15, Words(message), wrap: true));
        }
        return card;
    }

    // --- an order ----------------------------------------------------------------------

    /// <summary>How many things and what they cost; a click asks WhatsApp
    /// for what they are, and shows them under it.</summary>
    internal sealed class OrderView
    {
        private readonly MessageItem _message;
        private readonly OrderPart _order;
        private readonly TextBlock _many, _total;
        private readonly Border _under = new() { Visibility = Visibility.Collapsed };
        private readonly RotateTransform _turn = new();
        private readonly Button _head;
        private readonly Dictionary<OrderLine, Border> _pictures = [];
        private List<OrderLine>? _drawn;

        public OrderView(MessageItem message, OrderPart order)
        {
            _message = message;
            _order = order;
            _many = Said("", 13, Subtle(message));
            _total = Said("", 15, Words(message), strong: true);
            var words = new StackPanel { Children = { Said(order.Title.Length > 0 ? order.Title : Strings.T("Order"), 14, Words(message), strong: true), _many } };
            FrameworkElement chevron = FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 14, Subtle(message));
            chevron.RenderTransform = _turn;
            chevron.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            Grid line = InfoPieces.Columns(12, (Tile(message, FluentIcons.Cart), false), (words, true), (_total, false), (chevron, false));
            line.Padding = new Thickness(4, 0, 6, 0);
            _head = InfoPieces.Row(line, 52, Flip);
            var card = new StackPanel { Width = ShopWide, Margin = new Thickness(-4, 0, -4, 0), Tag = this, Children = { _head, _under } };
            if (order.Status switch
            {
                "accepted" => (Strings.T("Accepted"), message.FromMe ? MessageItem.OwnText : Agreed),
                "declined" => (Strings.T("Declined"), message.FromMe ? MessageItem.OwnText : InfoPieces.Danger),
                "waiting" => (Strings.T("Waiting for an answer"), Subtle(message)),
                _ => ("", null),
            } is ({ Length: > 0 } state, var ink))
            {
                card.Children.Add(new Border
                {
                    Margin = new Thickness(4, 6, 0, 0),
                    Padding = new Thickness(10, 1, 10, 3),
                    CornerRadius = new CornerRadius(10),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Background = Theme.Brush("SubtleFillColorSecondaryBrush"),
                    Child = Said(state, 12, ink, strong: true),
                });
            }
            if (order.Note.Length > 0)
            {
                TextBlock note = Said(order.Note, 15, Words(message), wrap: true);
                note.Margin = new Thickness(4, 6, 4, 0);
                card.Children.Add(note);
            }
            View = card;
            Show();
        }

        public FrameworkElement View { get; }

        private void Flip()
        {
            _message.OrderOpen = !_message.OrderOpen;
            if (_message.OrderOpen && _message.OrderLines is null)
            {
                _message.OrderFailed = "";
                Engine.GetOrder(_message.Chat, _message.Id);
            }
            Motion.Turn(_turn, _message.OrderOpen ? 180 : 0);
            Show();
        }

        /// <summary>As things stand: again when its lines come, or a picture
        /// of one of them.</summary>
        public void Show()
        {
            List<OrderLine>? lines = _message.OrderLines;
            _total.Text = (_message.OrderTotal ?? _order.Total)?.ToString() ?? "";
            int kinds = lines?.Count ?? 0, pieces = lines?.Sum(line => line.Count) ?? 0;
            _many.Text = lines is not null && pieces != kinds
                ? Strings.F($"{kinds} products · {pieces} pieces")
                : (lines is null ? _order.Items : kinds) is int many and not 1 ? (many > 0 ? Strings.F($"{many} products") : "") : Strings.T("1 product");
            bool open = _message.OrderOpen;
            AutomationProperties.SetName(_head, Strings.T(open ? "Hide what was ordered" : "Show what was ordered"));
            if (!open)
            {
                _under.Visibility = Visibility.Collapsed;
                return;
            }
            if (_turn.Angle == 0)
            {
                _turn.Angle = 180;
            }
            bool opening = _under.Visibility == Visibility.Collapsed;
            _under.Visibility = Visibility.Visible;
            if (lines is not null)
            {
                if (!ReferenceEquals(_drawn, lines))
                {
                    _drawn = lines;
                    _under.Child = Lines(lines);
                    opening = true;
                }
                foreach (OrderLine line in lines.Where(line => line.Picture.Length > 0))
                {
                    if (_pictures.TryGetValue(line, out Border? tile) && tile.Child is null)
                    {
                        tile.Child = new Image { Source = Pictures.FromBytes(Convert.FromBase64String(line.Picture)), Stretch = Stretch.UniformToFill };
                    }
                }
            }
            else if (_message.OrderFailed.Length > 0)
            {
                TextBlock why = Said(_message.OrderFailed == "offline" ? Strings.T("No connection. Try again") : Strings.T("Couldn't be read. Try again"), 13, Words(_message));
                Button again = InfoPieces.Quiet(why, 32, null, () =>
                {
                    _message.OrderFailed = "";
                    Engine.GetOrder(_message.Chat, _message.Id);
                    Show();
                });
                again.Padding = new Thickness(10, 0, 10, 0);
                again.HorizontalAlignment = HorizontalAlignment.Left;
                _under.Child = again;
            }
            else
            {
                _under.Child = new ProgressRing { Width = 18, Height = 18, Margin = new Thickness(0, 14, 0, 14), IsActive = true };
            }
            if (opening && View.IsLoaded)
            {
                Motion.FadeIn(_under);
            }
        }

        private StackPanel Lines(List<OrderLine> lines)
        {
            _pictures.Clear();
            var all = new StackPanel { Margin = new Thickness(4, 4, 4, 0) };
            all.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 0, 0, 4), Background = Theme.Brush("DividerStrokeColorDefaultBrush") });
            foreach (OrderLine line in lines)
            {
                var tile = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(6), Background = Theme.Brush("SubtleFillColorSecondaryBrush") };
                _pictures[line] = tile;
                string count = line.Count == 1 ? Strings.T("1 piece") : Strings.F($"{line.Count} pieces");
                var words = new StackPanel { Children = { Said(line.Name, 13.5, Words(_message)), Said(line.Choice.Length > 0 ? $"{count} · {line.Choice}" : count, 12, Subtle(_message)) } };
                ToolTipService.SetToolTip(words, line.Name);
                Grid row = InfoPieces.Columns(10, (tile, false), (words, true), (Said(line.Price?.ToString() ?? "", 13.5, Words(_message)), false));
                row.Padding = new Thickness(0);
                row.Height = 46;
                all.Children.Add(row);
            }
            return all;
        }
    }
}
