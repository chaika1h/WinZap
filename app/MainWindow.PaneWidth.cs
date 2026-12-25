using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// The list on the left, as in WhatsApp: one width for every section
/// (chats, calls, status, communities, media, settings), changed by
/// dragging its right edge; a double-click on the edge puts it back.
/// </summary>
public sealed partial class MainWindow
{
    private const double DefaultListWidth = 380;
    private const double MinListWidth = 280;
    /// <summary>Room always left beside the list for the open chat.</summary>
    private const double MinBeside = 420;

    /// <summary>Every section's left column: they all follow one width.</summary>
    private readonly List<ColumnDefinition> _listColumns = new();
    private readonly List<Border> _listGrips = new();

    /// <summary>The width the columns have now, as last set.</summary>
    private double _listShown = DefaultListWidth;
    private bool _gripDragging;
    private double _gripFrom;
    private double _gripStartWidth;

    /// <summary>The width as wanted (dragged or saved); a narrow window
    /// shows less of it, and gives it back when it grows.</summary>
    private double ListWidthWanted => _settings.ListWidth > 0 ? _settings.ListWidth : DefaultListWidth;

    /// <summary>A left column for a section, at the shared width.</summary>
    private ColumnDefinition ListColumn()
    {
        _listShown = ShownListWidth();
        var column = new ColumnDefinition { Width = new GridLength(_listShown) };
        _listColumns.Add(column);
        return column;
    }

    /// <summary>The chats' own column, from MainWindow.xaml, joins the others.</summary>
    private void BuildListWidth()
    {
        ColumnDefinition chats = ChatView.ColumnDefinitions[0];
        _listShown = ShownListWidth();
        chats.Width = new GridLength(_listShown);
        _listColumns.Add(chats);
        AddListGrip(ChatView);
        Root.SizeChanged += (_, _) => ApplyListWidth(ListWidthWanted);
    }

    /// <summary>How wide the list can be in the window as it is now.</summary>
    private double ShownListWidth(double? wanted = null)
    {
        double width = wanted ?? ListWidthWanted;
        double room = Root.ActualWidth > 0 ? Root.ActualWidth - _nav.CompactPaneLength - MinBeside : double.MaxValue;
        return Math.Max(MinListWidth, Math.Min(width, room));
    }

    private void ApplyListWidth(double wanted)
    {
        _listShown = ShownListWidth(wanted);
        var width = new GridLength(_listShown);
        foreach (ColumnDefinition column in _listColumns)
        {
            column.Width = width;
        }
        // Too narrow for both side by side: one at a time.
        ApplyNarrowLayout();
    }

    /// <summary>The edge between a section's list and what is beside it,
    /// dragged to resize: a thin strip over the start of the second column.</summary>
    private void AddListGrip(Grid layout)
    {
        var line = new Border
        {
            Width = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Res<Brush>("AccentFillColorDefaultBrush"),
            Opacity = 0,
        };
        var grip = new Border
        {
            Width = 8,
            Margin = new Thickness(-4, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = line,
        };
        ToolTipService.SetToolTip(grip, Strings.T("Drag to resize, double-click to reset"));
        Grid.SetColumn(grip, 1);
        Grid.SetRowSpan(grip, Math.Max(1, layout.RowDefinitions.Count));
        Canvas.SetZIndex(grip, 50);
        Cursors.Resize(grip);
        grip.PointerEntered += (_, _) => line.Opacity = 0.6;
        grip.PointerExited += (_, _) =>
        {
            if (!_gripDragging)
            {
                line.Opacity = 0;
            }
        };
        grip.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)
            {
                return;
            }
            _gripDragging = true;
            _gripFrom = args.GetCurrentPoint(Root).Position.X;
            // From the width set, not a column's measured one: the other
            // sections' columns are hidden and measure nothing.
            _gripStartWidth = _listShown;
            line.Opacity = 1;
            grip.CapturePointer(args.Pointer);
            args.Handled = true;
        };
        grip.PointerMoved += (_, args) =>
        {
            if (_gripDragging)
            {
                double x = args.GetCurrentPoint(Root).Position.X;
                ApplyListWidth(_gripStartWidth + x - _gripFrom);
                args.Handled = true;
            }
        };
        void End(PointerRoutedEventArgs args)
        {
            if (!_gripDragging)
            {
                return;
            }
            _gripDragging = false;
            line.Opacity = 0;
            grip.ReleasePointerCaptures();
            // Kept as shown: what the window had room for.
            _settings.ListWidth = Math.Round(_listShown);
            _settings.Save();
        }
        grip.PointerReleased += (_, args) => End(args);
        grip.PointerCaptureLost += (_, args) => End(args);
        grip.DoubleTapped += (_, args) =>
        {
            args.Handled = true;
            _settings.ListWidth = DefaultListWidth;
            _settings.Save();
            ApplyListWidth(DefaultListWidth);
        };
        _listGrips.Add(grip);
        layout.Children.Add(grip);
    }

    /// <summary>What the right side shows with nothing picked, as WhatsApp's
    /// empty side: a large icon and a line.</summary>
    private static FrameworkElement Placeholder(string glyph, string title, string text)
    {
        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8,
            MaxWidth = 380,
            Opacity = 0.7,
        };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontSize = 56 });
        panel.Children.Add(new TextBlock { Text = title, Style = Res<Style>("SubtitleTextBlockStyle"), HorizontalAlignment = HorizontalAlignment.Center });
        if (text.Length > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            });
        }
        return new Grid { Children = { panel } };
    }
}
