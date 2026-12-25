using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WinZap;

/// <summary>
/// Fluent 2 motion for voice-message transcripts inside chat bubbles:
/// <list type="bullet">
/// <item>Slide-up + fade entrance when a transcript card first appears.</item>
/// <item>Animated 3-bar audio equalizer + breathing shimmer lines while the transcriber is working.</item>
/// <item>Smooth, staggered word-by-word fade-in reveal (zero layout jitter) when the transcript arrives.</item>
/// </list>
/// Attached to the transcript <see cref="Border"/> via <c>local:TranscriptMotion.Message</c>.
/// </summary>
public sealed partial class TranscriptMotion : DependencyObject
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.RegisterAttached(
        "Message", typeof(MessageItem), typeof(TranscriptMotion), new PropertyMetadata(null, OnMessageChanged));

    public static MessageItem? GetMessage(DependencyObject element) => (MessageItem?)element.GetValue(MessageProperty);

    public static void SetMessage(DependencyObject element, MessageItem? value) => element.SetValue(MessageProperty, value);

    private static readonly DependencyProperty ControllerProperty = DependencyProperty.RegisterAttached(
        "Controller", typeof(object), typeof(TranscriptMotion), new PropertyMetadata(null));

    private static void OnMessageChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Border card)
        {
            return;
        }
        if (card.GetValue(ControllerProperty) is Controller existing)
        {
            existing.Detach();
            card.ClearValue(ControllerProperty);
        }
        Motion.Cancel(card);
        card.Opacity = 1;
        if (card.RenderTransform is TranslateTransform move)
        {
            move.X = 0;
            move.Y = 0;
        }
        if (args.NewValue is not MessageItem message)
        {
            return;
        }
        var controller = new Controller(card, message);
        card.SetValue(ControllerProperty, controller);
        controller.Attach();
    }

    private sealed class Controller
    {
        private const int MaxAnimatedRuns = 88;
        private const double WordFadeMs = 220.0;

        private readonly Border _card;
        private readonly MessageItem _message;
        private Grid? _host;
        private TextBlock? _textBlock;

        private DispatcherQueueTimer? _loadingTimer;
        private long _loadingStartTicks;
        private StackPanel? _loadingPanel;
        private TextBlock? _statusBlock;
        private readonly ScaleTransform[] _bars = new ScaleTransform[3];
        private readonly Border[] _shimmerLines = new Border[2];
        private bool _isLoadingShown;

        private DispatcherQueueTimer? _revealTimer;
        private long _revealStartTicks;
        private string? _revealingText;
        private List<Run>? _revealRuns;
        private Color _revealBaseColor;
        private SolidColorBrush? _revealOpaqueBrush;
        private double _revealStepMs;
        private int _revealDoneIndex;

        public Controller(Border card, MessageItem message)
        {
            _card = card;
            _message = message;
            ResolveElements();
        }

        private bool ResolveElements()
        {
            _host ??= _card.Child as Grid;
            if (_textBlock is null && _host is { Children.Count: > 0 })
            {
                for (int i = 0; i < _host.Children.Count; i++)
                {
                    if (_host.Children[i] is TextBlock tb)
                    {
                        _textBlock = tb;
                        break;
                    }
                }
            }
            return _host is not null && _textBlock is not null;
        }

        public void Attach()
        {
            _message.PropertyChanged += OnMessagePropertyChanged;
            _card.Loaded += OnCardLoaded;
            _card.Unloaded += OnCardUnloaded;
            Sync();
        }

        public void Detach()
        {
            _message.PropertyChanged -= OnMessagePropertyChanged;
            _card.Loaded -= OnCardLoaded;
            _card.Unloaded -= OnCardUnloaded;
            StopLoading();
            StopReveal(commitText: false);
            if (_loadingPanel is not null)
            {
                // The card's next message makes its own.
                _host?.Children.Remove(_loadingPanel);
                _loadingPanel = null;
            }
            if (_textBlock is not null)
            {
                Motion.Cancel(_textBlock);
                _textBlock.Opacity = 1;
                _textBlock.Visibility = Visibility.Visible;
                _textBlock.Inlines.Clear();
                _textBlock.Text = "";
            }
        }

        private void OnCardLoaded(object sender, RoutedEventArgs e)
        {
            Sync();
        }

        private void OnCardUnloaded(object sender, RoutedEventArgs e)
        {
            StopLoading();
            StopReveal(commitText: true);
        }

        private void OnMessagePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MessageItem.VoiceTranscribing)
                or nameof(MessageItem.VoiceTranscriptStatus)
                or nameof(MessageItem.VoiceTranscript))
            {
                Sync();
            }
        }

        private void Sync()
        {
            if (!ResolveElements())
            {
                return;
            }

            TextBlock textBlock = _textBlock!;

            if (_message.AnimateVoiceTranscriptEntry && (_message.VoiceTranscribing || _message.VoiceTranscript.Length > 0))
            {
                _message.AnimateVoiceTranscriptEntry = false;
                Motion.SlideUp(_card, distance: 6, milliseconds: Motion.Normal);
            }

            if (_message.VoiceTranscribing)
            {
                StopReveal(commitText: false);
                ShowLoading(_message.VoiceTranscriptStatus);
                return;
            }

            bool wasLoading = _isLoadingShown;
            StopLoading();

            string text = _message.VoiceTranscript;
            if (text.Length == 0)
            {
                StopReveal(commitText: false);
                Motion.Cancel(textBlock);
                textBlock.Opacity = 1;
                textBlock.Visibility = Visibility.Collapsed;
                textBlock.Inlines.Clear();
                textBlock.Text = "";
                return;
            }

            textBlock.Visibility = Visibility.Visible;

            if (_message.AnimateVoiceTranscript)
            {
                _message.AnimateVoiceTranscript = false;
                StartWordReveal(text);
                return;
            }

            // If we are already animating this exact text (e.g. a secondary PropertyChanged fired), let it continue.
            if (_revealingText == text && _revealTimer is not null)
            {
                return;
            }

            StopReveal(commitText: false);
            Motion.Cancel(textBlock);
            textBlock.Inlines.Clear();
            textBlock.Text = text;
            if (wasLoading)
            {
                textBlock.Opacity = 0;
                Motion.Fade(textBlock, 1, Motion.Fast, Motion.DecelerateMin);
            }
            else
            {
                textBlock.Opacity = 1;
            }
        }

        private void ShowLoading(string status)
        {
            if (_host is null || _textBlock is null)
            {
                return;
            }
            EnsureLoadingPanel();
            _textBlock.Visibility = Visibility.Collapsed;
            _loadingPanel!.Visibility = Visibility.Visible;
            _statusBlock!.Text = status.Length > 0 ? status : Strings.T("Transcribing…");
            ApplyLoadingBrushes();

            if (_isLoadingShown && _loadingTimer is not null)
            {
                return;
            }
            _isLoadingShown = true;
            _loadingStartTicks = Stopwatch.GetTimestamp();
            if ((_card.DispatcherQueue ?? DispatcherQueue.GetForCurrentThread()) is { } queue)
            {
                _loadingTimer ??= CreateTimer(queue, OnLoadingTick);
                _loadingTimer.Start();
            }
        }

        private void StopLoading()
        {
            _isLoadingShown = false;
            _loadingTimer?.Stop();
            if (_loadingPanel is not null)
            {
                _loadingPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void EnsureLoadingPanel()
        {
            if (_loadingPanel is not null || _host is null)
            {
                return;
            }

            var eqRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2.5,
                VerticalAlignment = VerticalAlignment.Center,
                Height = 14,
            };
            double[] heights = [9, 13, 10];
            for (int i = 0; i < 3; i++)
            {
                var scale = new ScaleTransform { ScaleY = 0.45 };
                _bars[i] = scale;
                eqRow.Children.Add(new Border
                {
                    Width = 2.5,
                    Height = heights[i],
                    CornerRadius = new CornerRadius(1.25),
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                    RenderTransform = scale,
                });
            }

            _statusBlock = new TextBlock
            {
                FontSize = 12,
                Opacity = 0.78,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            };

            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
            header.Children.Add(eqRow);
            header.Children.Add(_statusBlock);

            _shimmerLines[0] = new Border
            {
                Height = 5,
                Width = 196,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(2.5),
                Opacity = 0.16,
            };
            _shimmerLines[1] = new Border
            {
                Height = 5,
                Width = 126,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(2.5),
                Opacity = 0.12,
            };

            _loadingPanel = new StackPanel
            {
                Spacing = 6,
                Padding = new Thickness(0, 1, 0, 2),
                Visibility = Visibility.Collapsed,
            };
            _loadingPanel.Children.Add(header);
            _loadingPanel.Children.Add(_shimmerLines[0]);
            _loadingPanel.Children.Add(_shimmerLines[1]);

            _host.Children.Add(_loadingPanel);
        }

        private void ApplyLoadingBrushes()
        {
            if (_loadingPanel is null || _textBlock is null || _statusBlock is null)
            {
                return;
            }
            Color baseColor = ResolveBaseColor(_textBlock, _message);
            var textBrush = new SolidColorBrush(baseColor);
            _statusBlock.Foreground = textBrush;

            // Incoming bubbles highlight the equalizer with the Fluent accent color;
            // outgoing bubbles match their own bubble text color for crisp contrast.
            Brush eqBrush = !_message.FromMe
                ? (Theme.Brush("AccentTextFillColorPrimaryBrush") ?? textBrush)
                : textBrush;

            if (_loadingPanel.Children[0] is StackPanel header && header.Children[0] is StackPanel eqRow)
            {
                for (int i = 0; i < eqRow.Children.Count; i++)
                {
                    if (eqRow.Children[i] is Border bar)
                    {
                        bar.Background = eqBrush;
                    }
                }
            }

            var shimmerBrush = new SolidColorBrush(baseColor);
            _shimmerLines[0].Background = shimmerBrush;
            _shimmerLines[1].Background = shimmerBrush;
        }

        private void OnLoadingTick(DispatcherQueueTimer sender, object args)
        {
            if (!_isLoadingShown)
            {
                sender.Stop();
                return;
            }
            double t = Stopwatch.GetElapsedTime(_loadingStartTicks).TotalSeconds;
            // Three organic phase-offset sine waves for a calm Fluent 2 voice pulse.
            _bars[0].ScaleY = 0.34 + 0.66 * (0.5 + 0.5 * Math.Sin(t * 6.2));
            _bars[1].ScaleY = 0.34 + 0.66 * (0.5 + 0.5 * Math.Sin(t * 6.2 + 1.45));
            _bars[2].ScaleY = 0.34 + 0.66 * (0.5 + 0.5 * Math.Sin(t * 6.2 + 2.9));

            // Gentle staggered breathing on the two placeholder shimmer lines.
            _shimmerLines[0].Opacity = 0.11 + 0.15 * (0.5 + 0.5 * Math.Sin(t * 3.4));
            _shimmerLines[1].Opacity = 0.09 + 0.14 * (0.5 + 0.5 * Math.Sin(t * 3.4 - 0.95));
        }

        private void StartWordReveal(string text)
        {
            if (_textBlock is null)
            {
                return;
            }
            StopReveal(commitText: false);
            Motion.Cancel(_textBlock);

            DispatcherQueue? queue = _card.DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
            List<string> tokens = TokenizeWords(text);
            if (tokens.Count <= 1 || queue is null)
            {
                _textBlock.Inlines.Clear();
                _textBlock.Text = text;
                _textBlock.Opacity = 0;
                Motion.Fade(_textBlock, 1, Motion.Normal, Motion.DecelerateMax);
                return;
            }

            _revealBaseColor = ResolveBaseColor(_textBlock, _message);
            _revealOpaqueBrush = new SolidColorBrush(_revealBaseColor);
            _revealRuns = new List<Run>(tokens.Count);
            _textBlock.Opacity = 1;
            _textBlock.Text = "";
            _textBlock.Inlines.Clear();

            var hiddenBrush = new SolidColorBrush(Color.FromArgb(0, _revealBaseColor.R, _revealBaseColor.G, _revealBaseColor.B));
            foreach (string token in tokens)
            {
                var run = new Run { Text = token, Foreground = hiddenBrush };
                _revealRuns.Add(run);
                _textBlock.Inlines.Add(run);
            }

            _revealingText = text;
            _revealDoneIndex = 0;
            // Pace smoothly: ~42ms/word on short notes, capping total stagger near ~1.25s on long notes.
            _revealStepMs = Math.Clamp(1150.0 / tokens.Count, 16.0, 42.0);
            _revealStartTicks = Stopwatch.GetTimestamp();

            _revealTimer ??= CreateTimer(queue, OnRevealTick);
            _revealTimer.Start();
        }

        private void OnRevealTick(DispatcherQueueTimer sender, object args)
        {
            if (_revealRuns is null || _textBlock is null)
            {
                sender.Stop();
                return;
            }

            double elapsedMs = Stopwatch.GetElapsedTime(_revealStartTicks).TotalMilliseconds;
            byte targetA = _revealBaseColor.A;
            byte r = _revealBaseColor.R;
            byte g = _revealBaseColor.G;
            byte b = _revealBaseColor.B;
            SolidColorBrush opaque = _revealOpaqueBrush ??= new SolidColorBrush(_revealBaseColor);

            int count = _revealRuns.Count;
            while (_revealDoneIndex < count)
            {
                double startMs = _revealDoneIndex * _revealStepMs;
                if (elapsedMs < startMs + WordFadeMs)
                {
                    break;
                }
                _revealRuns[_revealDoneIndex].Foreground = opaque;
                _revealDoneIndex++;
            }

            for (int i = _revealDoneIndex; i < count; i++)
            {
                double local = elapsedMs - i * _revealStepMs;
                if (local <= 0)
                {
                    break;
                }
                double progress = Math.Clamp(local / WordFadeMs, 0.0, 1.0);
                // Fluent 2 decelerate feel (cubic ease-out) per word.
                // Assign a fresh brush per active step because WinUI 3 Run elements do not
                // reliably repaint when mutating SolidColorBrush.Color in place.
                double eased = 1.0 - Math.Pow(1.0 - progress, 3.0);
                byte alpha = (byte)Math.Round(targetA * eased);
                _revealRuns[i].Foreground = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
            }

            if (_revealDoneIndex >= count)
            {
                StopReveal(commitText: true);
            }
        }

        private void StopReveal(bool commitText)
        {
            _revealTimer?.Stop();
            string? text = _revealingText;
            _revealingText = null;
            _revealRuns = null;
            _revealOpaqueBrush = null;
            _revealDoneIndex = 0;
            if (commitText && _textBlock is not null && text is not null)
            {
                _textBlock.Inlines.Clear();
                _textBlock.Text = text;
            }
        }

        private static DispatcherQueueTimer CreateTimer(
            DispatcherQueue queue,
            Windows.Foundation.TypedEventHandler<DispatcherQueueTimer, object> tick)
        {
            DispatcherQueueTimer timer = queue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(16);
            timer.IsRepeating = true;
            timer.Tick += tick;
            return timer;
        }

        private static Color ResolveBaseColor(TextBlock textBlock, MessageItem message)
        {
            if (textBlock.Foreground is SolidColorBrush brush && brush.Color.A > 0)
            {
                return brush.Color;
            }
            if (message.FromMe && message.BubbleTextBrush is SolidColorBrush own && own.Color.A > 0)
            {
                return own.Color;
            }
            if (Theme.Brush("TextFillColorPrimaryBrush") is SolidColorBrush themeBrush && themeBrush.Color.A > 0)
            {
                return themeBrush.Color;
            }
            return textBlock.ActualTheme == ElementTheme.Dark ? Colors.White : Colors.Black;
        }

        /// <summary>Splits text into word-plus-trailing-whitespace tokens, merging pairs
        /// on very long transcripts so the inline tree stays lightweight.</summary>
        private static List<string> TokenizeWords(string text)
        {
            var words = new List<string>();
            int i = 0;
            int n = text.Length;
            while (i < n)
            {
                int start = i;
                while (i < n && !char.IsWhiteSpace(text[i]))
                {
                    i++;
                }
                while (i < n && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }
                words.Add(text[start..i]);
            }

            if (words.Count <= MaxAnimatedRuns)
            {
                return words;
            }

            int groupSize = (words.Count + MaxAnimatedRuns - 1) / MaxAnimatedRuns;
            var grouped = new List<string>((words.Count + groupSize - 1) / groupSize);
            for (int idx = 0; idx < words.Count; idx += groupSize)
            {
                int end = Math.Min(idx + groupSize, words.Count);
                grouped.Add(string.Concat(words.GetRange(idx, end - idx)));
            }
            return grouped;
        }
    }
}
