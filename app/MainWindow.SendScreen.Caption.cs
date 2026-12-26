using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace WinZap;

/// <summary>The send screen's foot: the caption in the chat's own message
/// box, the small pictures of several, and sending itself.</summary>
public sealed partial class MainWindow
{
    private sealed partial class SendScreen
    {
        private Border _composer = null!;
        private TextBox _caption = null!;
        private Button _more = null!, _emoji = null!, _send = null!;
        private TextBlock _sendCount = null!;
        private Border _sendBadge = null!;
        private FrameworkElement _sendIcon = null!;
        private ProgressRing _sendRing = null!;

        // --- the message box ---------------------------------------------------------

        private void BuildCaption()
        {
            _more = InfoPieces.Tool(FluentIcons.Plus, Strings.T("Add another file"), () => _ = AddAsync(), width: 34, height: 34, size: 18);
            _emoji = InfoPieces.Quiet(PanelIcons.Make(PanelIcons.Smile, 20), 34, Strings.T("Emoji"), () => _window.OpenEmojiPickerFor(_emoji, _caption));
            _emoji.Width = 34;
            _caption = new TextBox
            {
                FontSize = 15,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                MaxHeight = 96,
            };
            WithoutFrame(_caption);
            _caption.TextChanged += (_, _) =>
            {
                if (!_syncing && Item is MediaDraft item)
                {
                    item.Caption = _caption.Text;
                    SuggestMentions();
                    SyncTiles();
                }
            };
            _caption.SelectionChanged += (_, _) => SuggestMentions();
            _caption.LostFocus += (_, _) => _window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_caption.FocusState == FocusState.Unfocused && !_mentions.Pressed)
                {
                    HideMentions();
                }
            });
            _caption.PreviewKeyDown += CaptionKey;
            _caption.Paste += async (_, args) =>
            {
                try
                {
                    DataPackageView copied = Clipboard.GetContent();
                    if (!HasMedia(copied))
                    {
                        return;
                    }
                    args.Handled = true;
                    await _window.TakeAsync(copied);
                }
                catch (Exception)
                {
                    // The clipboard held by another app for a moment: text as usual.
                }
            };

            _sendCount = new TextBlock { FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            _sendBadge = new Border
            {
                MinWidth = 20,
                Height = 20,
                Padding = new Thickness(6, 1, 6, 0),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = _sendCount,
            };
            _sendIcon = FluentIcons.Make(FluentIcons.Send, 17, Theme.Brush("TextOnAccentFillColorPrimaryBrush"));
            _sendRing = new ProgressRing
            {
                Width = 16,
                Height = 16,
                IsActive = false,
                Visibility = Visibility.Collapsed,
                Foreground = Theme.Brush("TextOnAccentFillColorPrimaryBrush"),
            };
            _send = new Button
            {
                Style = Res<Style>("AccentButtonStyle"),
                Height = 34,
                MinHeight = 0,
                Padding = new Thickness(15, 0, 13, 0),
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center,
                AllowFocusOnInteraction = false,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = Strings.T("Send"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                        _sendBadge,
                        _sendIcon,
                        _sendRing,
                    },
                },
            };
            InChatColour(_send);
            _send.Click += (_, _) => Send();

            var row = new Grid { ColumnSpacing = 2, Children = { _more, _emoji, _caption, _send } };
            foreach (bool fills in new[] { false, false, true, false })
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = fills ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            }
            Grid.SetColumn(_emoji, 1);
            Grid.SetColumn(_caption, 2);
            Grid.SetColumn(_send, 3);
            // Where the chat's own message box is, and as high.
            _composer = new Border
            {
                Margin = new Thickness(14, 0, 14, 8),
                Padding = new Thickness(5, 3, 4, 3),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Background = Theme.Brush("AcrylicInAppFillColorDefaultBrush"),
                BorderBrush = Theme.Brush("SurfaceStrokeColorFlyoutBrush"),
                Shadow = new ThemeShadow(),
                Translation = new System.Numerics.Vector3(0, 0, 24),
                Child = row,
            };
            _mentions = new SuggestList(_ => PickMention());
            if (_chat.IsGroup && !_window._mentionMembers.ContainsKey(_chat.Id) && _window._mentionAsked.Add(_chat.Id))
            {
                Engine.MentionMembers(_chat.Id);
            }
        }

        private void SyncCaption(MediaDraft item)
        {
            bool words = item.Kind != "audio";
            _caption.PlaceholderText = !words ? Strings.T("Sound is sent without a caption")
                : !Many ? Strings.T("Add a caption")
                : item.Kind switch
                {
                    "image" => Strings.T("Add a caption to this photo"),
                    "video" => Strings.T("Add a caption to this video"),
                    _ => Strings.T("Add a caption to this document"),
                };
            _caption.IsEnabled = words && !_sending;
            _more.IsEnabled = !_sending;
            _emoji.IsEnabled = words && !_sending;
            _send.IsEnabled = !_sending;
            _sendRing.IsActive = _sending;
            _sendRing.Visibility = _sending ? Visibility.Visible : Visibility.Collapsed;
            _sendIcon.Visibility = _sending ? Visibility.Collapsed : Visibility.Visible;
            _sendBadge.Visibility = Many ? Visibility.Visible : Visibility.Collapsed;
            _sendCount.Text = _drafts.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
            AutomationProperties.SetName(_send, Many ? Strings.F($"Send ({_drafts.Count})") : Strings.T("Send"));
            if (_caption.Text != item.Caption)
            {
                _syncing = true;
                _caption.Text = item.Caption;
                _caption.SelectionStart = item.Caption.Length;
                _syncing = false;
                HideMentions();
            }
        }

        private void CaptionKey(object sender, KeyRoutedEventArgs args)
        {
            if (_mentions.Open)
            {
                switch (args.Key)
                {
                    case VirtualKey.Down or VirtualKey.Up:
                        _mentions.Move(args.Key == VirtualKey.Down ? 1 : -1);
                        args.Handled = true;
                        return;
                    case VirtualKey.Enter or VirtualKey.Tab:
                        PickMention();
                        args.Handled = true;
                        return;
                    case VirtualKey.Escape:
                        DismissMentions();
                        args.Handled = true;
                        return;
                }
            }
            if (args.Key == VirtualKey.Enter && _window._settings.EnterSends && !Down(VirtualKey.Shift))
            {
                args.Handled = true;
                Send();
            }
        }

        // --- people named with "@", in a group ------------------------------------------

        private SuggestList _mentions = null!;
        private List<(string Id, string Name, string Number)> _mentioned = new();
        private (int Start, int End)? _mentionAt;
        private int _mentionDismissed = -1;

        private void HideMentions()
        {
            _mentions.Hide();
            _mentionAt = null;
            _mentioned = new();
        }

        private void DismissMentions()
        {
            _mentionDismissed = _mentionAt?.Start ?? -1;
            HideMentions();
        }

        private void PickMention()
        {
            if (_mentionAt is not (int start, int end) || _mentions.Selected >= _mentioned.Count || Item is not MediaDraft item)
            {
                return;
            }
            (string id, string name, _) = _mentioned[_mentions.Selected];
            string label = name.TrimStart('~');
            string text = _caption.Text;
            end = Math.Clamp(end, start, text.Length);
            HideMentions();
            item.Mentions.RemoveAll(mention => mention.Id == id);
            item.Mentions.Add((label, id));
            string inserted = "@" + label + " ";
            _caption.Text = text[..start] + inserted + text[end..];
            _caption.SelectionStart = start + inserted.Length;
            _caption.SelectionLength = 0;
            _caption.Focus(FocusState.Programmatic);
        }

        /// <summary>Who may be meant by what is typed after an "@"; again
        /// when the group's people come.</summary>
        public void SuggestMentions()
        {
            if (!_chat.IsGroup || _syncing || _sending || _closed || Item is not MediaDraft item)
            {
                HideMentions();
                return;
            }
            string text = _caption.Text;
            int caret = _caption.SelectionLength == 0 ? _caption.SelectionStart : -1;
            (int Start, string Query)? mention = ActiveMention(text, caret);
            if (mention is (int pickedAt, _) && AlreadyPicked(text, pickedAt, item.Mentions))
            {
                mention = null;
            }
            if (_mentionDismissed >= 0 && mention?.Start != _mentionDismissed)
            {
                _mentionDismissed = -1;
            }
            if (mention is not (int at, string who) || at == _mentionDismissed
                || _window.MatchMentionMembers(_chat, who) is not { Count: > 0 } people)
            {
                HideMentions();
                return;
            }
            _mentioned = people;
            _mentionAt = (at, caret);
            _mentions.Show("people", people.ConvertAll(person => person.Id), row => _window.MentionRow(_chat, people[row], who), _caption, at);
        }

        // --- the small pictures of several --------------------------------------------

        private ScrollViewer _tileScroll = null!;
        private StackPanel _tileRow = null!;
        private readonly Dictionary<MediaDraft, SendTile> _tiles = new();
        private MediaDraft? _tileSeen;

        private void BuildTiles()
        {
            _tileRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            _tileScroll = new ScrollViewer
            {
                Content = _tileRow,
                Margin = new Thickness(16, 0, 16, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                HorizontalScrollMode = ScrollMode.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Visibility = Visibility.Collapsed,
            };
        }

        private void SyncTiles()
        {
            if (!Many)
            {
                // One alone needs no picture of itself.
                _tileScroll.Visibility = Visibility.Collapsed;
                return;
            }
            bool first = _tileScroll.Visibility == Visibility.Collapsed;
            _tileScroll.Visibility = Visibility.Visible;
            foreach (MediaDraft gone in _tiles.Keys.Where(item => !_drafts.Contains(item)).ToArray())
            {
                _tileRow.Children.Remove(_tiles[gone].View);
                _tiles.Remove(gone);
            }
            for (int at = 0; at < _drafts.Count; at++)
            {
                MediaDraft item = _drafts[at];
                if (!_tiles.TryGetValue(item, out SendTile? tile))
                {
                    _tiles[item] = tile = new SendTile(() => Select(_drafts.IndexOf(item)), () => Remove(item));
                    _tileRow.Children.Insert(Math.Min(at, _tileRow.Children.Count), tile.View);
                    if (!first)
                    {
                        Motion.PopIn(tile.View);
                    }
                    if (item.Kind == "document")
                    {
                        _ = ReadPdfAsync(item);
                    }
                }
                tile.Show(item.Preview, item.FileName, item.Kind, once: item.ViewOnce, said: item.Caption.Trim().Length > 0, picked: at == _selected, still: _sending);
                if (at == _selected && !ReferenceEquals(_tileSeen, item))
                {
                    _tileSeen = item;
                    tile.View.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = Motion.Enabled, HorizontalAlignmentRatio = 0.5 });
                }
            }
            if (first)
            {
                Motion.SlideUp(_tileScroll);
            }
        }

        // --- sending ---------------------------------------------------------------------

        private bool _sending;
        private string _progress = "";
        private CancellationTokenSource? _stopping;

        /// <summary>What is being done is done, what was done is made into
        /// files of its own, and all of it goes. When something can't be
        /// made, it is shown and nothing is sent.</summary>
        private async void Send()
        {
            if (_sending || _closed || _drafts.Count == 0)
            {
                return;
            }
            Use(PhotoTool.None, focus: false);
            HideMentions();
            if (_drafts.TrueForAll(Ready))
            {
                End(true);
                return;
            }
            Pause();
            _sending = true;
            using var stopping = new CancellationTokenSource();
            _stopping = stopping;
            Lock(true);
            MediaDraft? failed = null;
            try
            {
                foreach (MediaDraft item in _drafts.ToArray())
                {
                    if (!Ready(item) && !(item.Kind == "video" ? await RenderAsync(item, stopping.Token) : await MakeAsync(item)))
                    {
                        failed = item;
                        break;
                    }
                }
            }
            catch (Exception error)
            {
                CrashLog.Write("making what is sent", error);
                failed = Item;
            }
            _stopping = null;
            _sending = false;
            _progress = "";
            if (_closed)
            {
                return;
            }
            if (failed is null && !stopping.IsCancellationRequested)
            {
                End(true);
                return;
            }
            if (failed is not null && _drafts.IndexOf(failed) is int at and >= 0)
            {
                _selected = at;
            }
            Lock(false);
            Show();
            TakeKeyboard();
        }

        private static bool Ready(MediaDraft item) => item.Kind switch
        {
            "image" => item.PhotoReady,
            "video" => item.VideoReady(),
            _ => true,
        };

        private void Lock(bool on)
        {
            _roomHost.IsHitTestVisible = !on;
            _filmRow.IsHitTestVisible = !on;
            _filmRow.Opacity = on ? 0.5 : 1;
            _tileScroll.IsHitTestVisible = !on;
            Sync();
        }
    }

    /// <summary>A text box with nothing round it: what it lies on is its frame.</summary>
    private static void WithoutFrame(TextBox box)
    {
        foreach (string key in new[]
        {
            "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled",
        })
        {
            box.Resources[key] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        box.BorderThickness = new Thickness(0);
        box.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        box.MinHeight = 34;
        box.Padding = new Thickness(4, 6, 10, 6);
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.VerticalAlignment = VerticalAlignment.Center;
        box.SelectionHighlightColor = ChatAccent.Selection;
    }
}
