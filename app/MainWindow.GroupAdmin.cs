using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A group's info as its admins see it in WhatsApp: a menu on each member
/// (make admin, dismiss, remove), adding members and the invite link at the
/// top of the list, the group's settings, and its name and description to
/// edit. And for everyone: their own row, opening their own info, with their
/// tag in the group to add or change.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The group whose invite link page is open, and its link.</summary>
    private string? _inviteFor;
    private TextBlock? _inviteLink;

    /// <summary>The profile (our about, username) was asked for once.</summary>
    private bool _profileAsked;

    /// <summary>Our own about, as the profile has it.</summary>
    private string OwnAbout() => _aboutEmoji.Length > 0 ? $"{_aboutEmoji} {_aboutText}".Trim() : _aboutText.Trim();

    /// <summary>Our name, as anybody's is shown; without one our username, as
    /// for whoever is known only by theirs.</summary>
    private string OwnName() => _meName.Text.Length > 0 ? _meName.Text : _meUsername.Length > 0 ? "@" + _meUsername : "";

    private string OwnTitle() => OwnName() is { Length: > 0 } name ? Strings.F($"{name} (You)") : Strings.T("You");

    /// <summary>What our own info was built with: our name and username.</summary>
    private (string Name, string Username) _ownShown;

    private void AskProfileOnce()
    {
        if (!_profileAsked && !_aboutLoaded)
        {
            _profileAsked = true;
            Engine.GetProfile();
        }
    }

    // --- a member's menu --------------------------------------------------------

    /// <summary>The ⌄ on a member's row, under the pointer or while the
    /// keyboard is on the row, and the same
    /// menu on a right-click: message them, and for admins, make them an
    /// admin or not, or remove them.</summary>
    /// <param name="end">What is at the row's right end: it makes room for
    /// the ⌄, which takes none in the rows not pointed at.</param>
    private void AddMemberMenu(Button row, StackPanel end, string group, string groupName, string id, string jid, string name, bool admin, bool iAmAdmin)
    {
        Button chevron = null!;
        bool over = false, keyed = false, open = false;
        void Point()
        {
            bool shown = over || keyed || open;
            if (shown == (chevron.Visibility == Visibility.Visible))
            {
                return;
            }
            chevron.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            // Pointed at again part way, it starts anew.
            Motion.Cancel(end);
            if (shown && Motion.Enabled)
            {
                // What was there glides over to its new place.
                double room = chevron.Width + end.Spacing;
                var move = end.RenderTransform as TranslateTransform ?? new TranslateTransform();
                end.RenderTransform = move;
                var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
                story.Children.Add(Motion.Tween(move, "X", room, 0, Motion.Fast, Motion.DecelerateMid));
                story.Children.Add(Motion.Tween(chevron, "Opacity", 0, 1, Motion.Fast, Motion.DecelerateMin));
                Motion.Play(end, story);
            }
        }
        MenuFlyout Menu()
        {
            var menu = WindowMenu();
            menu.Items.Add(MenuItem(Strings.F($"Message {name}"), "\uE8BD", () =>
            {
                HideDetails();
                OpenChatById(id, name);
            }));
            if (iAmAdmin)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(admin
                    ? MenuItem(Strings.T("Dismiss as admin"), "\uE8F8", () => Engine.GroupMember(group, jid, "demote"))
                    : MenuItem(Strings.T("Make group admin"), "\uE8FA", () => Engine.GroupMember(group, jid, "promote")));
                var remove = MenuItem(Strings.T("Remove"), "\uE738", () => _ = RemoveMemberAsync(group, groupName, jid, name));
                remove.Foreground = DangerBrush;
                menu.Items.Add(remove);
            }
            // Its button stays while it is open.
            open = true;
            menu.Closed += (_, _) =>
            {
                open = false;
                Point();
            };
            return menu;
        }
        chevron = InfoPieces.Quiet(FluentIcons.MakeSmall(FluentIcons.Small.ChevronDown, 14), 28, Strings.T("Member options"), () => Menu().ShowAt(chevron));
        chevron.Width = 28;
        chevron.Visibility = Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chevron, Strings.F($"Options for {name}"));
        end.Children.Add(chevron);
        row.PointerEntered += (_, _) =>
        {
            over = true;
            Point();
        };
        void Leave()
        {
            over = false;
            Point();
        }
        row.PointerExited += (_, _) => Leave();
        row.PointerCanceled += (_, _) => Leave();
        // Tab goes from the row to its button: heard of either, the row asks
        // which of the two the keyboard is on.
        void Focused()
        {
            object? at = row.XamlRoot is null ? null : FocusManager.GetFocusedElement(row.XamlRoot);
            keyed = at is Control { FocusState: FocusState.Keyboard } on && (Equals(on, row) || Equals(on, chevron));
            Point();
        }
        row.GotFocus += (_, _) => Focused();
        row.LostFocus += (_, _) => Focused();
        row.ContextRequested += (_, args) =>
        {
            args.Handled = true;
            if (args.TryGetPosition(row, out Windows.Foundation.Point at))
            {
                Menu().ShowAt(row, at);
            }
            else
            {
                Menu().ShowAt(row);
            }
        };
    }

    private async Task RemoveMemberAsync(string group, string groupName, string jid, string name)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.F($"Remove {name}?"),
            Content = new TextBlock
            {
                Text = Strings.F($"{name} will be removed from \"{groupName}\"."),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Strings.T("Remove"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            Engine.GroupMember(group, jid, "remove");
        }
    }

    // --- our own row and tag --------------------------------------------------

    /// <summary>Under "You" in a group's list: our tag, or a way to add one.
    /// Either opens the tag's editor; a click on it does only that.</summary>
    private Button OwnLabelButton(string group, string groupName, string label)
    {
        TextBlock words = InfoPieces.Words(label.Length > 0 ? label : Strings.T("Add member tag"), 12.5, second: true);
        if (label.Length == 0)
        {
            words.Foreground = group == _open?.Id ? ChatAccent.Text : Res<Brush>("AccentTextFillColorPrimaryBrush");
        }
        words.MaxWidth = 180;
        Button button = InfoPieces.Quiet(words, 20, label.Length > 0 ? Strings.T("Edit your member tag") : Strings.T("Add a member tag"),
            () => _ = EditOwnLabelAsync(group, groupName, label));
        // Its words start where the name does, and its light a little before.
        button.Padding = new Thickness(4, 0, 4, 1);
        button.Margin = new Thickness(-4, 0, -4, 0);
        button.CornerRadius = new CornerRadius(4);
        return button;
    }

    /// <summary>WhatsApp's member tag editor: what it is, the box (30
    /// characters), and how it looks in a message.</summary>
    private async Task EditOwnLabelAsync(string group, string groupName, string label)
    {
        AskProfileOnce();
        const int Limit = 30;
        var box = new TextBox
        {
            PlaceholderText = Strings.T("Member tag"),
            Text = label,
            MaxLength = Limit,
        };
        var count = new TextBlock
        {
            Text = $"{label.Length}/{Limit}",
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
        };
        // The preview: our picture and a bubble with our name and the tag.
        var tagLine = new TextBlock
        {
            Text = label.Length > 0 ? label : Strings.T("Member tag appears here"),
            Style = Res<Style>("CaptionTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var bubble = new StackPanel { Spacing = 4 };
        bubble.Children.Add(new TextBlock
        {
            Text = OwnTitle(),
            Style = Res<Style>("CaptionTextBlockStyle"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
        });
        bubble.Children.Add(tagLine);
        foreach (double width in new[] { 1.0, 1.0, 0.6 })
        {
            var bar = new Border
            {
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = Res<Brush>("ControlStrongFillColorDisabledBrush") ?? Res<Brush>("SubtleFillColorSecondaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 2, 0, 0),
            };
            bar.Loaded += (_, _) => bar.Width = Math.Max(40, (bubble.ActualWidth - 4) * width);
            bubble.Children.Add(bar);
        }
        var preview = new Grid
        {
            ColumnSpacing = 8,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultBrush"),
            Background = Res<Brush>("LayerFillColorDefaultBrush"),
        };
        preview.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        preview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        PersonPicture picture = Picture(_me, _meName.Text, false, 32);
        picture.VerticalAlignment = VerticalAlignment.Top;
        preview.Children.Add(picture);
        var bubbleBorder = new Border
        {
            Padding = new Thickness(10, 6, 10, 8),
            CornerRadius = new CornerRadius(8),
            Background = Res<Brush>("CardBackgroundFillColorDefaultBrush"),
            Child = bubble,
        };
        Grid.SetColumn(bubbleBorder, 1);
        preview.Children.Add(bubbleBorder);

        var content = new StackPanel { Spacing = 8, Width = 380 };
        content.Children.Add(new TextBlock
        {
            Text = groupName.ToUpperInvariant(),
            Style = Res<Style>("BodyStrongTextBlockStyle"),
            Foreground = Res<Brush>("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        content.Children.Add(new TextBlock
        {
            Text = Strings.T("Share more about yourself or your role with this group. All group members and anyone who joins can see your tag."),
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(box);
        content.Children.Add(count);
        content.Children.Add(new TextBlock { Text = Strings.T("Preview"), Style = Res<Style>("BodyStrongTextBlockStyle") });
        content.Children.Add(preview);

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Content = content,
            PrimaryButtonText = Strings.T("Save"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        // The title, with a bin to remove a tag there is.
        bool remove = false;
        var title = new Grid();
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Children.Add(new TextBlock { Text = label.Length > 0 ? Strings.T("Edit member tag") : Strings.T("Add member tag"), VerticalAlignment = VerticalAlignment.Center });
        if (label.Length > 0)
        {
            Button bin = IconButton("", Strings.T("Remove member tag"), () =>
            {
                remove = true;
                dialog.Hide();
            }, 16);
            Grid.SetColumn(bin, 1);
            title.Children.Add(bin);
        }
        dialog.Title = title;
        box.TextChanged += (_, _) =>
        {
            string text = box.Text.Trim();
            count.Text = $"{box.Text.Length}/{Limit}";
            tagLine.Text = text.Length > 0 ? text : Strings.T("Member tag appears here");
            dialog.IsPrimaryButtonEnabled = text.Length > 0 && text != label;
        };
        ContentDialogResult result = await HeadedDialog.AskAsync(dialog);
        if (remove)
        {
            Engine.SetMemberLabel(group, "");
        }
        else if (result == ContentDialogResult.Primary && box.Text.Trim().Length > 0)
        {
            Engine.SetMemberLabel(group, box.Text.Trim());
        }
    }

    /// <summary>Our own contact info, as WhatsApp shows it from a group's
    /// list: our picture and name, the number and username, the about, starred
    /// messages and encryption.</summary>
    private void BuildOwnInfo(JsonElement json)
    {
        AskProfileOnce();
        string chat = json.GetProperty("chat").GetString() ?? _me;
        string username = Text(json, "username");
        if (username.Length > 0)
        {
            _meUsername = username;
        }
        _ownShown = (_meName.Text, _meUsername);
        PersonPicture picture = PlacePicture(chat, _meName.Text, group: false);
        _infoName.Text = OwnTitle();
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        top.Children.Add(FaceButton(Strings.T("View photo"), _ => ShowFullPicture(chat, _meName.Text, picture.ProfilePicture)));
        top.Children.Add(InfoName(OwnTitle(), verified: false, pencil: null));
        AddPersonLines(top, chat, OwnName(), "+" + chat.Split('@')[0], _meUsername, null);
        // It may come later, from the profile or with everyone's.
        _personAbout = new InfoAbout(OwnAbout());
        top.Children.Add(_personAbout.View);
        _detailsBody.Children.Add(top);
        _detailsBody.Children.Add(InfoPieces.Card(new Thickness(4, 5, 4, 5),
            InfoPieces.Setting(FluentIcons.Star, Strings.T("Starred messages"), CountText(StarredOf(chat)), () => ShowStarredPane(chat, _meName.Text), out _infoStarred)));
        _infoStarredOf = chat;
        // It has no media card, which would have asked how many there are.
        AskStrip(chat);
        _detailsBody.Children.Add(InfoFoot(Strings.T("Messages are end-to-end encrypted. No one outside your chats, not even WhatsApp, can read them."), null));
    }

    /// <summary>Our profile arrived: our own info and our row follow it.</summary>
    private void OwnProfileChanged()
    {
        string about = OwnAbout();
        if (_detailsFor == _me && _personAbout is { } own && about.Length > 0)
        {
            own.Text = about;
        }
        // Not known yet as it was built, or changed since: built again.
        if (_me.Length > 0 && _detailsFor == _me && _detailsBuiltFor == _me && _ownShown != (_meName.Text, _meUsername))
        {
            _ownShown = (_meName.Text, _meUsername);
            _detailsShown = null;
            Engine.GetChatDetails(_me);
        }
        if (_me.Length > 0 && _memberAbouts.TryGetValue(_me.Split('@')[0], out MemberLine? line) && about.Length > 0)
        {
            line.About = about;
        }
    }

    // --- name and description ---------------------------------------------------

    private async Task EditGroupTextAsync(string group, string what, string current)
    {
        bool name = what == "name";
        var box = new TextBox
        {
            PlaceholderText = name ? Strings.T("Group name") : Strings.T("Add group description"),
            MaxLength = name ? 100 : 2048,
            AcceptsReturn = !name,
            TextWrapping = name ? TextWrapping.NoWrap : TextWrapping.Wrap,
            MinHeight = name ? 0 : 120,
            Width = 380,
        };
        box.Text = current;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = name ? Strings.T("Group name") : Strings.T("Group description"),
            Content = box,
            PrimaryButtonText = Strings.T("Save"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        box.TextChanged += (_, _) =>
        {
            string text = box.Text.Trim();
            dialog.IsPrimaryButtonEnabled = text != current.Trim() && (!name || text.Length > 0);
        };
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            Engine.SetGroupText(group, what, box.Text.Trim());
        }
    }

    // --- group settings and the invite link ---------------------------------------

    /// <summary>WhatsApp's group permissions: what members can do, and
    /// whether admins approve who joins or receive member reports.</summary>
    private void ShowGroupSettingsPage(string group, bool locked, bool announce, bool adminAdd, bool approval, bool allowAdminReports) =>
        ShowDetailsPage(Strings.T("Group permissions"), body =>
        {
            FrameworkElement Toggle(string glyph, string title, string about, bool on, Action<bool> changed)
            {
                var toggle = new ToggleSwitch { IsOn = on, OnContent = "", OffContent = "", MinWidth = 0 };
                toggle.Toggled += (_, _) => changed(toggle.IsOn);
                var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = title });
                text.Children.Add(Hint(about));
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                Grid.SetColumn(toggle, 2);
                row.Children.Add(toggle);
                return row;
            }
            body.Children.Add(PageHeading(Strings.T("Members can:")));
            var members = Card();
            members.Children.Add(Toggle("", Strings.T("Edit group settings"),
                Strings.T("The group's name, picture and description, the disappearing messages timer, and keeping or unkeeping messages."),
                !locked, on => Engine.SetGroupSetting(group, "locked", !on)));
            members.Children.Add(Toggle("", Strings.T("Send new messages"), Strings.T("Turned off, only admins can send messages."),
                !announce, on => Engine.SetGroupSetting(group, "announce", !on)));
            members.Children.Add(Toggle("", Strings.T("Add other members"), Strings.T("Turned off, only admins can add people to the group."),
                !adminAdd, on => Engine.SetGroupSetting(group, "admin_add", !on)));
            members.Children.Add(Toggle("\uE7BA", Strings.T("Report messages to admins"),
                Strings.T("Let members flag messages in this group for admins to review."),
                allowAdminReports, on => Engine.SetGroupSetting(group, "allow_admin_reports", on)));
            body.Children.Add(Wrap(members));
            body.Children.Add(PageHeading(Strings.T("Admins can:")));
            var admins = Card();
            admins.Children.Add(Toggle("", Strings.T("Approve new members"),
                Strings.T("Turned on, admins must approve anyone who wants to join the group."),
                approval, on => Engine.SetGroupSetting(group, "approval", on)));
            body.Children.Add(Wrap(admins));
        });

    // --- pending join requests --------------------------------------------------

    private string? _joinRequestsFor;
    private StackPanel? _joinRequestsList;

    private void ShowJoinRequestsPage(string group) => ShowDetailsPage(Strings.T("Pending requests"), body =>
    {
        _joinRequestsFor = group;
        _joinRequestsList = new StackPanel { Spacing = 8 };
        _joinRequestsList.Children.Add(Hint(Strings.T("Loading pending requests…")));
        body.Children.Add(_joinRequestsList);
        Engine.GetJoinRequests(group);
    });

    private void JoinRequestsArrived(JsonElement json)
    {
        string group = json.GetProperty("chat").GetString() ?? "";
        if (group != _joinRequestsFor || !_detailsPageOpen || _joinRequestsList is null)
        {
            return;
        }
        _joinRequestsList.Children.Clear();
        var items = new List<(string Id, string Jid, string Name, long Ts)>();
        foreach (JsonElement req in json.GetProperty("requests").EnumerateArray())
        {
            string id = req.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() ?? "" : "";
            string jid = req.TryGetProperty("jid", out JsonElement jidEl) ? jidEl.GetString() ?? "" : id;
            string name = req.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() ?? "" : id;
            long ts = req.TryGetProperty("ts", out JsonElement tsEl) ? tsEl.GetInt64() : 0;
            if (jid.Length > 0)
            {
                items.Add((id, jid, name.Length > 0 ? name : id, ts));
            }
        }
        if (items.Count == 0)
        {
            _joinRequestsList.Children.Add(Hint(Strings.T("No pending requests to join this group.")));
            return;
        }
        if (items.Count > 1)
        {
            var bulk = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var approveAll = new Button { Content = Strings.T("Approve all"), Style = Res<Style>("AccentButtonStyle") };
            approveAll.Click += (_, _) =>
            {
                Engine.ResolveJoinRequests(group, items.Select(i => i.Jid), approve: true);
                Engine.GetJoinRequests(group);
            };
            var rejectAll = new Button { Content = Strings.T("Decline all") };
            rejectAll.Click += (_, _) =>
            {
                Engine.ResolveJoinRequests(group, items.Select(i => i.Jid), approve: false);
                Engine.GetJoinRequests(group);
            };
            bulk.Children.Add(approveAll);
            bulk.Children.Add(rejectAll);
            _joinRequestsList.Children.Add(bulk);
        }
        var card = Card();
        foreach ((string id, string jid, string name, long ts) in items)
        {
            string memberJid = jid;
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(InfoPicture(id, name, false, 36));
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
            if (ts > 0)
            {
                text.Children.Add(Hint(DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("g")));
            }
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            Button approve = IconButton("\uE73E", Strings.T("Approve"), () =>
            {
                Engine.ResolveJoinRequests(group, new[] { memberJid }, approve: true);
                _joinRequestsList.Children.Clear();
                _joinRequestsList.Children.Add(Hint(Strings.T("Updating…")));
                Engine.GetJoinRequests(group);
            }, 14);
            Grid.SetColumn(approve, 2);
            row.Children.Add(approve);
            Button reject = IconButton("\uE711", Strings.T("Decline"), () =>
            {
                Engine.ResolveJoinRequests(group, new[] { memberJid }, approve: false);
                _joinRequestsList.Children.Clear();
                _joinRequestsList.Children.Add(Hint(Strings.T("Updating…")));
                Engine.GetJoinRequests(group);
            }, 14);
            Grid.SetColumn(reject, 3);
            row.Children.Add(reject);
            card.Children.Add(row);
        }
        _joinRequestsList.Children.Add(Wrap(card));
    }

    // --- group icon editing -----------------------------------------------------

    private void ShowGroupPictureMenu(string group, string name, FrameworkElement anchor, ImageSource? current)
    {
        var menu = WindowMenu();
        if (current is not null)
        {
            menu.Items.Add(MenuItem(Strings.T("View photo"), "\uE8B9", () => ShowFullPicture(group, name, current)));
        }
        menu.Items.Add(MenuItem(Strings.T("Upload photo"), "\uE898", () => _ = UploadGroupPictureAsync(group)));
        menu.Items.Add(MenuItem(Strings.T("Take photo"), "\uE722", () => _ = TakeGroupPictureAsync(group)));
        if (current is not null)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            MenuFlyoutItem remove = MenuItem(Strings.T("Remove photo"), "\uE74D", () => Engine.SetGroupPicture(group, null));
            remove.Foreground = DangerBrush;
            menu.Items.Add(remove);
        }
        menu.ShowAt(anchor);
    }

    private async Task TakeGroupPictureAsync(string group)
    {
        if (await TakePhotoAsync(Strings.T("Take a group photo")) is { } file)
        {
            await SendPictureForAsync(file, group);
        }
    }

    private async Task UploadGroupPictureAsync(string group)
    {
        if (await PickPictureFileAsync() is Windows.Storage.StorageFile file)
        {
            await SendPictureForAsync(file, group);
        }
    }

    /// <summary>A picture from the computer, for a group's icon.</summary>
    private async Task<Windows.Storage.StorageFile?> PickPictureFileAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
            ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail,
        };
        foreach (string type in new[] { ".jpg", ".jpeg", ".png", ".bmp", ".webp" })
        {
            picker.FileTypeFilter.Add(type);
        }
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        return await picker.PickSingleFileAsync();
    }

    private void ShowInvitePage(string group, string name, bool community = false) => ShowDetailsPage(
        Strings.T(community ? "Invite to community via link" : "Invite to group via link"), body =>
    {
        _inviteFor = group;
        var top = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) };
        top.Children.Add(community ? TileAvatar(group, 80, square: true) : InfoPicture(group, name, true, 80));
        top.Children.Add(new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center, Style = Res<Style>("BodyStrongTextBlockStyle") });
        _inviteLink = new TextBlock
        {
            Text = Strings.T("Getting the link…"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = Res<Brush>("AccentTextFillColorPrimaryBrush"),
        };
        top.Children.Add(_inviteLink);
        body.Children.Add(top);
        body.Children.Add(Hint(Strings.T(community
            ? "Anyone with WhatsApp can follow this link to join this community. Only share it with people you trust."
            : "Anyone with WhatsApp can follow this link to join this group. Only share it with people you trust.")));
        var card = Card();
        card.Children.Add(ClickableRow(CardRow("", Strings.T("Copy link"), null), () =>
        {
            if (_inviteLink?.Text.StartsWith("https://", StringComparison.Ordinal) == true)
            {
                CopyText(_inviteLink.Text);
                Toast(Strings.T("Link copied"), ToastKind.Success);
            }
        }));
        card.Children.Add(ClickableRow(CardRow("", Strings.T("Reset link"), null), () => _ = ResetInviteAsync(group)));
        body.Children.Add(Wrap(card));
        Engine.GetInviteLink(group);
    });

    private async Task ResetInviteAsync(string group)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Reset this link?"),
            Content = new TextBlock
            {
                Text = Strings.T("The current link stops working, and no one can join with it."),
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = Strings.T("Reset link"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await HeadedDialog.AskAsync(dialog) == ContentDialogResult.Primary)
        {
            if (_inviteLink is not null)
            {
                _inviteLink.Text = Strings.T("Getting the link…");
            }
            Engine.GetInviteLink(group, reset: true);
        }
    }

    /// <summary>The "invite_link" event.</summary>
    private void InviteLinkArrived(JsonElement json)
    {
        string group = json.GetProperty("chat").GetString() ?? "";
        if (group != _inviteFor || !_detailsPageOpen || _inviteLink is null)
        {
            return;
        }
        _inviteLink.Text = json.GetProperty("link").GetString() ?? "";
        if (json.GetProperty("reset").GetBoolean())
        {
            Toast(Strings.T("Link reset. The old one no longer works."), ToastKind.Success);
        }
    }
}
