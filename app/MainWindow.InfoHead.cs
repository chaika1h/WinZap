using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;

namespace WinZap;

/// <summary>
/// The top of the info pane: who it is about, large, on the light of their
/// picture. As the pane is scrolled the picture goes into the header, small,
/// and the name after it, so both stay in sight; Windows' compositor moves
/// them with the scrolling itself (expressions of how far it is), so they
/// never lag a frame behind it.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The picture at the top, and in the header.</summary>
    private const double InfoFace = 104, InfoFaceSmall = 28;
    /// <summary>Where the content starts, under the header.</summary>
    private const double InfoTop = 56, InfoHeaderHeight = 48;
    /// <summary>The picture's place in the header.</summary>
    private const double InfoFaceLeft = 52, InfoFaceTop = 10;

    /// <summary>How strong the light of a picture is.</summary>
    private const double GlowStrength = 0.42;

    private Image _infoGlow = null!;
    /// <summary>The picture: moved with the content as that comes in, and
    /// inside it (<see cref="_infoFaceHeld"/>) by the scrolling.</summary>
    private Grid _infoFace = null!;
    private Grid _infoFaceHeld = null!;
    private Border _infoGround = null!;
    private TextBlock _infoName = null!;
    /// <summary>What the expressions know besides the scrolling: where the
    /// picture stands, and whether a page (no picture) is shown.</summary>
    private CompositionPropertySet? _infoPlace;
    /// <summary>How far the pane is scrolled, and what is worked out of it.
    /// An expression doesn't hold on to what it reads: let go of here, both
    /// were collected after a while, and the picture stayed where it was,
    /// over the members scrolled under it.</summary>
    private CompositionPropertySet? _infoScrolled, _infoGone;
    /// <summary>Whose picture is there, while the pane is open.</summary>
    private string? _infoFaceFor;
    /// <summary>The files of the pictures that came, by whose they are: the
    /// glow is made of the file.</summary>
    private readonly Dictionary<string, string> _pictureFiles = new();

    private void BuildDetailsPanel()
    {
        _detailsBody = new StackPanel
        {
            Padding = new Thickness(14, InfoTop, 14, 18),
            // Between the cards too, the wheel scrolls it.
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        _detailsScroll = new ScrollViewer { Content = _detailsBody };
        _infoGlow = new Image
        {
            Height = InfoGlow.Height,
            Stretch = Stretch.Fill,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        // How strong it is, and (around it) how it comes and goes.
        var glow = new Grid { Opacity = GlowStrength, IsHitTestVisible = false, Children = { _infoGlow } };

        _detailsTitle = InfoPieces.Words("", 14, strong: true);
        _detailsTitle.Margin = new Thickness(InfoFaceLeft, 0, 14, 0);
        _infoName = InfoPieces.Words("", 14.5, strong: true);
        _infoName.Margin = new Thickness(InfoFaceLeft + InfoFaceSmall + 10, 0, 14, 0);
        _infoName.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(_infoName, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        _infoGround = new Border
        {
            Background = Res<Brush>("AcrylicInAppFillColorDefaultBrush") ?? Res<Brush>("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = Res<Brush>("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            IsHitTestVisible = false,
        };
        // Close, or (in someone's info opened from a group's) back to it.
        _detailsClose = PanelTab.Quiet(new Grid(), 36, 6);
        _detailsClose.Width = 36;
        _detailsClose.Margin = new Thickness(8, 0, 0, 0);
        _detailsClose.HorizontalAlignment = HorizontalAlignment.Left;
        _detailsClose.Click += (_, _) =>
        {
            if (!DetailsBack())
            {
                HideDetails();
            }
        };
        var header = new Grid
        {
            Height = InfoHeaderHeight,
            VerticalAlignment = VerticalAlignment.Top,
            Children = { _infoGround, _detailsTitle, _infoName, _detailsClose },
        };

        _infoFaceHeld = new Grid();
        _infoFace = new Grid
        {
            Width = InfoFace,
            Height = InfoFace,
            Margin = new Thickness(0, InfoTop, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Children = { _infoFaceHeld },
        };
        _detailsPanel = SidePane(new Grid { Children = { glow, _detailsScroll, header, _infoFace } });
        _detailsScroll.SizeChanged += (_, args) =>
        {
            TieHeadToScroll();
            _infoPlace?.InsertScalar("Left", (float)((args.NewSize.Width - InfoFace) / 2));
        };
        // Over what is under it, the header takes the clicks.
        _detailsScroll.ViewChanged += (_, _) => _infoGround.IsHitTestVisible = _detailsScroll.VerticalOffset > (_detailsPageOpen ? 12 : 130);

        Theme.Changed += InfoThemeChanged;

        // The header's picture and name open it, as in WhatsApp.
        Cursors.Clickable(_headerPicture);
        Cursors.Clickable(ChatTitle);
        Cursors.Clickable(_headerSubtitle);
        _headerPicture.Tapped += (_, _) => ToggleDetails();
        ChatTitle.Tapped += (_, _) => ToggleDetails();
        _headerSubtitle.Tapped += (_, _) => ToggleDetails();
    }

    /// <summary>The picture, the names, the header's ground and the glow
    /// follow the scrolling, from its first layout on.</summary>
    private void TieHeadToScroll()
    {
        if (_infoPlace is not null)
        {
            return;
        }
        CompositionPropertySet scroll = ElementCompositionPreview.GetScrollViewerManipulationPropertySet(_detailsScroll);
        _infoScrolled = scroll;
        Compositor compositor = scroll.Compositor;
        CompositionPropertySet place = compositor.CreatePropertySet();
        _infoPlace = place;
        place.InsertScalar("Left", (float)((PaneWidth - InfoFace) / 2));
        place.InsertScalar("Page", _detailsPageOpen ? 1 : 0);
        CompositionPropertySet gone = compositor.CreatePropertySet();
        _infoGone = gone;
        gone.InsertScalar("Up", 0);
        gone.InsertScalar("Named", 0);
        ExpressionAnimation Follow(string expression)
        {
            ExpressionAnimation follow = compositor.CreateExpressionAnimation(expression);
            foreach ((string name, CompositionPropertySet known) in new[] { ("scroll", scroll), ("place", place), ("gone", gone) })
            {
                if (expression.Contains(name + ".", StringComparison.Ordinal))
                {
                    follow.SetReferenceParameter(name, known);
                }
            }
            return follow;
        }
        // How far up the picture is, and how far the name is in the header.
        // Without Windows' animations each goes in one step.
        bool still = !Motion.Enabled;
        gone.StartAnimation("Up", Follow(still
            ? "-scroll.Translation.Y < 112 ? 0 : 1"
            : "Clamp(-scroll.Translation.Y / 112, 0, 1)"));
        gone.StartAnimation("Named", Follow(still
            ? "-scroll.Translation.Y < 118 ? 0 : 1"
            : "Clamp((-scroll.Translation.Y - 118) / 26, 0, 1)"));

        const string smaller = "1 - gone.Up * 0.7308";
        Visual face = ElementCompositionPreview.GetElementVisual(_infoFaceHeld);
        ElementCompositionPreview.SetIsTranslationEnabled(_infoFaceHeld, true);
        face.StartAnimation("Translation", Follow(FormattableString.Invariant(
            $"Vector3((place.Left - {InfoFaceLeft}) * -gone.Up, {InfoTop - InfoFaceTop} * -gone.Up, 0)")));
        face.StartAnimation("Scale", Follow($"Vector3({smaller}, {smaller}, 1)"));

        ElementCompositionPreview.GetElementVisual(_detailsTitle).StartAnimation("Opacity", Follow("Clamp(Max(place.Page, 1 - gone.Up * 3), 0, 1)"));
        Visual name = ElementCompositionPreview.GetElementVisual(_infoName);
        ElementCompositionPreview.SetIsTranslationEnabled(_infoName, true);
        name.StartAnimation("Opacity", Follow("gone.Named * (1 - place.Page)"));
        name.StartAnimation("Translation", Follow("Vector3(0, 8 - gone.Named * 8, 0)"));
        ElementCompositionPreview.GetElementVisual(_infoGround).StartAnimation("Opacity",
            Follow("place.Page > 0.5 ? Clamp(-scroll.Translation.Y / 12, 0, 1) : gone.Named"));
        ElementCompositionPreview.GetElementVisual(_infoGlow).StartAnimation("Opacity", Follow("1 - gone.Up * 0.6"));
    }

    /// <summary>The header's button: a back arrow while there is something to
    /// go back to, else the close cross.</summary>
    private void UpdateDetailsClose()
    {
        bool back = _detailsBack.Count > 0 || _detailsPageOpen;
        _detailsClose.Content = FluentIcons.Make(back ? FluentIcons.Back : FluentIcons.Dismiss, back ? 19 : 18);
        string tip = back ? Strings.T("Back (Esc)") : Strings.T("Close chat info (Esc)");
        ToolTipService.SetToolTip(_detailsClose, tip);
        AutomationProperties.SetName(_detailsClose, tip);
    }

    /// <summary>Whether the pane shows one of its pages (a title alone) or
    /// somebody's info (their picture and the light of it).</summary>
    private void HeadFor(bool page)
    {
        _infoPlace?.InsertScalar("Page", page ? 1 : 0);
        _infoFace.Visibility = page ? Visibility.Collapsed : Visibility.Visible;
        if (page)
        {
            ShowGlow(null);
        }
        _infoGround.IsHitTestVisible = false;
    }

    // --- the picture -----------------------------------------------------------

    /// <summary>Whose picture stands at the top: the same one stays when
    /// their info is built again (another would fade in again, a flash).</summary>
    private void PlaceFace(string id, string name, Func<FrameworkElement> make)
    {
        _infoName.Text = name;
        HeadFor(page: false);
        if (_infoFaceFor != id || _infoFaceHeld.Children.Count == 0)
        {
            _infoFaceFor = id;
            _infoFaceHeld.Children.Clear();
            _infoFaceHeld.Children.Add(make());
        }
        GlowOf(id);
    }

    /// <summary>A person's or a group's picture there.</summary>
    /// <returns>It, for what a click on it shows.</returns>
    private PersonPicture PlacePicture(string id, string name, bool group)
    {
        if (_infoFaceFor == id && _infoFaceHeld.Children.FirstOrDefault() is PersonPicture kept)
        {
            if (kept.ProfilePicture is null)
            {
                // Still waiting for it: waiting again (the list of those
                // waiting was cleared with the rest).
                kept.DisplayName = MessageItem.AvatarDisplayName(name);
                if (!_detailsPictures.TryGetValue(id, out List<PersonPicture>? waiting))
                {
                    _detailsPictures[id] = waiting = [];
                }
                waiting.Add(kept);
                _infoPictures.Add(kept);
            }
            PlaceFace(id, name, () => kept);
            return kept;
        }
        PersonPicture? made = null;
        _infoFaceFor = null;
        PlaceFace(id, name, () => made = InfoPicture(id, name, group, InfoFace));
        // The small preview first; the full picture, sharp at this size, after.
        WantHiRes(id, made!);
        return made!;
    }

    /// <summary>The picture at the top, if it is theirs.</summary>
    private PersonPicture? FaceOf(string id) =>
        _infoFaceFor == id ? _infoFaceHeld.Children.FirstOrDefault() as PersonPicture : null;

    /// <summary>Whether the top has a community's tile, theirs.</summary>
    private bool TileOf(string id) =>
        _infoFaceFor == id && _infoFaceHeld.Children.FirstOrDefault() is FrameworkElement and not PersonPicture;

    /// <summary>They have no picture any more: nor does the top.</summary>
    private void FaceGone(string id)
    {
        if (FaceOf(id) is { ProfilePicture: not null } face)
        {
            face.Tag = null;
            face.ProfilePicture = null;
            Faces.ShowNone(face, id.EndsWith("@g.us", StringComparison.Ordinal));
        }
        else if (TileOf(id))
        {
            NewTile(id);
        }
    }

    /// <summary>They have another picture: a community's tile is made again,
    /// and waits for it.</summary>
    /// <returns>Anyone else's, for the new one to be put in.</returns>
    private PersonPicture? FaceChanged(string id)
    {
        if (TileOf(id))
        {
            NewTile(id);
        }
        if (FaceOf(id) is not PersonPicture face)
        {
            return null;
        }
        face.Tag = null;
        return face;
    }

    private void NewTile(string id)
    {
        _infoFaceHeld.Children.Clear();
        _infoFaceHeld.Children.Add(TileAvatar(id, InfoFace, square: true));
    }

    /// <summary>Where the picture is in the content: what is clicked, and
    /// reached with the keyboard, as the picture itself is drawn over it.</summary>
    private static Button FaceButton(string tip, Action<Button> click)
    {
        Button button = PanelTab.Quiet(new Grid(), InfoFace, InfoFace / 2);
        button.Width = InfoFace;
        button.HorizontalAlignment = HorizontalAlignment.Center;
        var nothing = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        button.Resources["ButtonBackgroundPointerOver"] = nothing;
        button.Resources["ButtonBackgroundPressed"] = nothing;
        ToolTipService.SetToolTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click(button);
        return button;
    }

    // --- its light ---------------------------------------------------------------

    /// <summary>A picture came, or that there is none: the light is made of
    /// it, should it be theirs.</summary>
    private void KeepPictureFile(string id, string path)
    {
        _pictureFiles[id] = path;
        if (id == _infoFaceFor && _detailsFor == id && !_detailsPageOpen)
        {
            GlowOf(id);
        }
    }

    /// <summary>Somebody's picture's file, as far as it is known; else empty.</summary>
    private string PictureFile(string id) => _pictureFiles.GetValueOrDefault(id)
        ?? _allChats.FirstOrDefault(chat => chat.Id == id)?.AvatarPath ?? "";

    /// <summary>The last light asked for: one made meanwhile for an earlier
    /// picture is not shown.</summary>
    private int _glowAsked;

    /// <summary>The light of somebody's picture: made of its file when there
    /// is one, else of their default picture's colour. The one before it
    /// stays until it is made.</summary>
    private async void GlowOf(string id)
    {
        int asked = ++_glowAsked;
        string path = PictureFile(id);
        if (path.Length == 0 || !File.Exists(path))
        {
            ShowGlow(InfoGlow.Of(Faces.Glow(id)));
            return;
        }
        if (InfoGlow.Known(path) is { } known)
        {
            ShowGlow(known);
            return;
        }
        ImageSource? made = await InfoGlow.Of(path);
        if (asked == _glowAsked && _infoFaceFor == id && !_detailsPageOpen)
        {
            ShowGlow(made ?? InfoGlow.Of(Faces.Glow(id)));
        }
    }

    /// <summary>The same light for another pane: whoever asks sees to it
    /// that it is still wanted when it comes.</summary>
    private async Task<ImageSource> LightOf(string id)
    {
        string path = _pictureFiles.GetValueOrDefault(id)
            ?? _allChats.FirstOrDefault(chat => chat.Id == id)?.AvatarPath ?? "";
        return (path.Length > 0 && File.Exists(path) ? await InfoGlow.Of(path) : null) ?? InfoGlow.Of(Faces.Glow(id));
    }

    private void ShowGlow(ImageSource? glow)
    {
        if (ReferenceEquals(_infoGlow.Source, glow))
        {
            return;
        }
        _infoGlow.Source = glow;
        if (glow is not null && _infoGlow.Parent is FrameworkElement around && Motion.Enabled)
        {
            around.Opacity = 0;
            Motion.Fade(around, GlowStrength, Motion.Normal, Motion.DecelerateMin);
        }
    }
}
