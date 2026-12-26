using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// A community of our own: the one dialog that makes it (its name and what
/// it is about; its groups are added on its page), and what the section shows
/// to somebody who is in none.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The dialog a community is made in, while it is up.</summary>
    private sealed class CommunityMaker(ContentDialog dialog)
    {
        public ContentDialog Dialog => dialog;

        /// <summary>The name of the one asked for, until the server has made
        /// it. One whose dialog was closed meanwhile is made all the same: the
        /// next dialog has nothing to do with it.</summary>
        public string? Asked { get; set; }

        /// <summary>Puts it back as it was, with why nothing was made.</summary>
        public Action<string> Failed { get; set; } = _ => { };
    }

    private CommunityMaker? _newCommunity;

    private async void ShowNewCommunity()
    {
        var name = new TextBox { PlaceholderText = Strings.T("Community name"), MaxLength = 100 };
        var about = new TextBox
        {
            PlaceholderText = Strings.T("What is it about, and who is it for?"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxLength = 2048,
        };
        Border lines = PlainField(about);
        lines.Height = double.NaN;
        about.MinHeight = 72;
        about.MaxHeight = 140;
        about.VerticalAlignment = VerticalAlignment.Top;
        about.VerticalContentAlignment = VerticalAlignment.Top;

        TextBlock words = InfoPieces.Words("", 12.5, second: true);
        words.TextWrapping = TextWrapping.Wrap;
        words.LineHeight = 18;
        FrameworkElement sign = FluentIcons.Make(FluentIcons.Megaphone, 18, Res<Brush>("AccentTextFillColorPrimaryBrush"));
        sign.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(words, 1);
        var note = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(7),
            Background = Res<Brush>("SubtleFillColorSecondaryBrush"),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
            Children = { sign, words },
        };
        FrameworkElement art = CommunityArt(76, 50);
        art.Margin = new Thickness(0, 6, 0, 8);
        ContentDialog dialog = HeadedDialog.Make(Content.XamlRoot, Strings.T("New community"),
            new StackPanel { Spacing = 10, Children = { art, PlainField(name), lines, note } });
        dialog.CloseButtonText = Strings.T("Cancel");
        dialog.DefaultButton = ContentDialogButton.Primary;
        var maker = new CommunityMaker(dialog);
        void Ready(string why)
        {
            bool making = maker.Asked is not null;
            words.Text = why.Length > 0 ? why
                : Strings.T("Its announcements are there from the start, and only admins write in them. Groups are added in the next step.");
            words.Foreground = why.Length > 0 ? InfoPieces.Danger : Res<Brush>("TextFillColorSecondaryBrush");
            dialog.PrimaryButtonText = making ? Strings.T("Creating…") : Strings.T("Create");
            dialog.IsPrimaryButtonEnabled = !making && name.Text.Trim().Length > 0;
            name.IsEnabled = about.IsEnabled = !making;
        }
        Ready("");
        name.TextChanged += (_, _) => Ready("");
        dialog.Opened += (_, _) => name.Focus(FocusState.Programmatic);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            // It goes once the community is there.
            args.Cancel = true;
            string called = name.Text.Trim();
            if (called.Length == 0 || maker.Asked is not null)
            {
                return;
            }
            maker.Asked = called;
            Ready("");
            Engine.CreateCommunity(called, about.Text.Trim());
        };
        maker.Failed = why =>
        {
            maker.Asked = null;
            Ready(why);
        };
        _newCommunity = maker;
        await HeadedDialog.AskAsync(dialog);
        if (_newCommunity == maker)
        {
            _newCommunity = null;
        }
    }

    /// <summary>The "community_created" event: its page opens, to put groups
    /// in it.</summary>
    private void CommunityCreatedArrived(JsonElement json)
    {
        string community = Text(json, "community");
        string name = Text(json, "name");
        // Its dialog may have been closed before it was there.
        bool waited = _newCommunity?.Asked == name;
        if (waited)
        {
            _newCommunity?.Dialog.Hide();
        }
        if (CommunityName(community).Length == 0)
        {
            _communityMade = (community, name);
        }
        bool here = _listMode == "communities" && _activePage == "chats";
        if (here)
        {
            RebuildCommunityList();
        }
        if (here && waited)
        {
            OpenCommunityPage(community);
        }
        else
        {
            Toast(Strings.F($"{name} created"), ToastKind.Success);
        }
    }

    /// <summary>A community, and the groups that come together in it, each as
    /// one without a picture looks everywhere.</summary>
    private static FrameworkElement CommunityArt(double whole, double one)
    {
        Border Group(string colour, HorizontalAlignment side)
        {
            Border group = IconTile(FluentIcons.Filled.People, Faces.Ground(colour), Faces.Ink(colour), one, square: false);
            group.HorizontalAlignment = side;
            group.VerticalAlignment = VerticalAlignment.Center;
            return group;
        }
        Border community = IconTile(FluentIcons.Filled.Community, Res<Brush>("AccentFillColorDefaultBrush")!,
            Res<Brush>("TextOnAccentFillColorPrimaryBrush")!, whole, square: true, scale: 0.58);
        community.HorizontalAlignment = HorizontalAlignment.Center;
        return new Grid
        {
            Width = whole + (one * 1.7),
            Height = whole,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Group("a", HorizontalAlignment.Left), Group("e", HorizontalAlignment.Right), community },
        };
    }

    /// <summary>The right of the section for somebody in no community.</summary>
    private Grid BuildFirstCommunity(out StackPanel parts)
    {
        TextBlock title = InfoPieces.Words(Strings.T("Bring your groups together"), 22, strong: true);
        TextBlock line = InfoPieces.Words(
            Strings.T("A neighbourhood, a school or a club: the groups that belong together are in one community, and an announcement reaches all of them at once."), 14, second: true);
        line.LineHeight = 21;
        foreach (TextBlock text in new[] { title, line })
        {
            text.TextWrapping = TextWrapping.Wrap;
            text.TextAlignment = TextAlignment.Center;
            text.HorizontalAlignment = HorizontalAlignment.Center;
        }
        title.Margin = new Thickness(0, 22, 0, 0);
        line.Margin = new Thickness(0, 8, 0, 20);
        var fresh = new Button
        {
            Content = Strings.T("New community"),
            Style = Res<Style>("AccentButtonStyle"),
            MinHeight = 36,
            Padding = new Thickness(22, 0, 22, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        fresh.Click += (_, _) => ShowNewCommunity();
        parts = new StackPanel
        {
            MaxWidth = StartWidth,
            Margin = new Thickness(24, 24, 24, 24),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { CommunityArt(96, 64), title, line, fresh },
        };
        var foot = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(16, 8, 16, 18),
            Children =
            {
                FluentIcons.MakeSmall(FluentIcons.Small.Lock, 14, Res<Brush>("TextFillColorSecondaryBrush")),
                InfoPieces.Words(Strings.T("Messages are end-to-end encrypted"), 12.5, second: true),
            },
        };
        Grid.SetRow(foot, 1);
        return new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                new RowDefinition { Height = GridLength.Auto },
            },
            Children = { parts, foot },
        };
    }
}
