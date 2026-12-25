using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace WinZap;

/// <summary>
/// Light, dark or Windows' own (Settings > Chats > Theme, as WhatsApp's),
/// followed while WinZap runs, PowerToys' Light Switch included: everything
/// on screen changes with it, the title bar's buttons too, through a quick
/// fade from the old look to the new.
/// </summary>
public sealed partial class MainWindow
{
    private readonly UISettings _uiSettings = new();
    private bool _themeSwitching;
    /// <summary>A theme asked for while a switch was going: done after it.</summary>
    private ElementTheme? _themeNext;

    private void StartTheme()
    {
        Theme.AddProbes(Root);
        ElementTheme first = WantedTheme();
        Theme.Current = first;
        Root.RequestedTheme = first;
        // Windows switched between light and dark (by hand, on a schedule,
        // or by PowerToys).
        _uiSettings.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            // The taskbar's own mode may have changed: the tray's logo and jump list follow it.
            _tray?.SetIcon(Theme.TrayLogo(_trayUnread));
            ScheduleJumpListRefresh();
            if (_settings.Theme is not ("light" or "dark"))
            {
                _ = SwitchThemeAsync(WantedTheme(), animate: true);
            }
        });
        // Anything else that changed the theme under us: the brushes follow.
        Root.ActualThemeChanged += (_, _) =>
        {
            if (!_themeSwitching && Root.ActualTheme != Theme.Current)
            {
                _ = SwitchThemeAsync(Root.ActualTheme, animate: false);
            }
        };
    }

    /// <summary>The theme the setting asks for now.</summary>
    private ElementTheme WantedTheme() => _settings.Theme switch
    {
        "light" => ElementTheme.Light,
        "dark" => ElementTheme.Dark,
        _ => SystemTheme(),
    };

    /// <summary>Windows' app mode: a dark background colour means dark.</summary>
    private ElementTheme SystemTheme()
    {
        try
        {
            Color background = _uiSettings.GetColorValue(UIColorType.Background);
            return background.R + background.G + background.B < 384 ? ElementTheme.Dark : ElementTheme.Light;
        }
        catch (Exception)
        {
            return Application.Current.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        }
    }

    /// <summary>To the other theme: a picture of the window as it is lies
    /// over it while everything changes underneath, then fades away.</summary>
    private async Task SwitchThemeAsync(ElementTheme to, bool animate)
    {
        if (_themeSwitching)
        {
            // Windows can change twice in a moment: the last one wins.
            _themeNext = to;
            return;
        }
        if (to == Theme.Current && Root.RequestedTheme == to)
        {
            return;
        }
        _themeSwitching = true;
        try
        {
            ElementTheme from = Theme.Current;
            Image? cover = null;
            if (animate && Root.ActualWidth > 0 && Root.ActualHeight > 0 && AppWindow.IsVisible)
            {
                try
                {
                    var picture = new RenderTargetBitmap();
                    await picture.RenderAsync(Root);
                    cover = new Image
                    {
                        Source = picture,
                        Stretch = Stretch.Fill,
                        IsHitTestVisible = false,
                        Width = Root.ActualWidth,
                        Height = Root.ActualHeight,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                    };
                    Grid.SetRowSpan(cover, 99);
                    Grid.SetColumnSpan(cover, 99);
                    Canvas.SetZIndex(cover, 2000);
                    Root.Children.Add(cover);
                }
                catch (Exception)
                {
                    cover = null;
                }
            }
            Theme.Current = to;
            Root.RequestedTheme = to;
            ThemeStubbornParts(to);
            // XAML's own {ThemeResource} brushes move first; then only what
            // code set is swapped, so those are left to follow by themselves.
            await Task.Yield();
            Theme.Swap(from, to, ThemeRoots());
            // Refresh stubborn templated controls (AutoSuggestBox/TextBox
            // placeholders) after the theme pass so WinUI doesn't revert them.
            ThemeStubbornControls(to);
            // The chat list's rows, made again: rows kept aside for reuse
            // were out of the window during the change.
            DataTemplate? rows = ChatList.ItemTemplate;
            ChatList.ItemTemplate = null;
            ChatList.ItemTemplate = rows;
            // The chat's bubbles too: theirs ({ThemeResource} in the bubble
            // templates: the time, a member's tag, a quote's words, the
            // unread pill, the react button) kept the old theme otherwise.
            DataTemplateSelector? bubbles = MessageList.ItemTemplateSelector;
            bool atEnd = _stickToEnd;
            MessageList.ItemTemplateSelector = null;
            MessageList.ItemTemplateSelector = bubbles;
            if (atEnd)
            {
                ScrollToEnd();
            }
            foreach (MessageItem message in Messages)
            {
                message.ThemeChanged();
            }
            foreach (ChatItem chat in _allChats)
            {
                chat.ThemeChanged();
            }
            TitleBarFor(to);
            _callWindow?.SetTheme(to);
            Theme.RaiseChanged();
            if (cover is not null)
            {
                var fade = new DoubleAnimation
                {
                    From = 1,
                    To = 0,
                    Duration = TimeSpan.FromMilliseconds(320),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                Storyboard.SetTarget(fade, cover);
                Storyboard.SetTargetProperty(fade, "Opacity");
                var story = new Storyboard { Children = { fade } };
                Image done = cover;
                story.Completed += (_, _) => Root.Children.Remove(done);
                story.Begin();
            }
        }
        finally
        {
            _themeSwitching = false;
        }
        if (_themeNext is ElementTheme next)
        {
            _themeNext = null;
            await SwitchThemeAsync(next, animate: false);
        }
    }

    /// <summary>Parts that kept the old theme's look when only the window
    /// was told (the sidebar's icons stayed dark on dark, the message bar
    /// light on dark): told the theme themselves, and the sidebar's icons
    /// made again, which then take the new theme's colour.</summary>
    private void ThemeStubbornParts(ElementTheme to)
    {
        foreach (FrameworkElement? part in new FrameworkElement?[] { _nav, ComposerArea, _selectBar, _recordBar, _searchField, _mwContent })
        {
            if (part is not null)
            {
                part.RequestedTheme = to;
            }
        }
        foreach (NavigationViewItem item in _navItems.Values)
        {
            if (item.Icon is FontIcon icon)
            {
                item.Icon = new FontIcon { Glyph = icon.Glyph, FontFamily = icon.FontFamily, FontSize = icon.FontSize };
            }
        }
    }

    /// <summary>What WinUI's own templates keep in the old theme, wherever
    /// it is: an AutoSuggestBox/TextBox's hint ("Search…", "Type a message")
    /// — AutoSuggestBox's template ignores TextBox.PlaceholderForeground and
    /// sets Foreground directly on PlaceholderTextContentPresenter.</summary>
    private void ThemeStubbornControls(ElementTheme to, DependencyObject? singleRoot = null)
    {
        Brush? hint = Theme.Lookup("TextControlPlaceholderForeground", to) as Brush;
        Brush? hintDisabled = Theme.Lookup("TextControlPlaceholderForegroundDisabled", to) as Brush;
        var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        var pending = singleRoot is not null
            ? new Stack<DependencyObject>()
            : new Stack<DependencyObject>(ThemeRoots());
        if (singleRoot is not null)
        {
            pending.Push(singleRoot);
        }
        while (pending.Count > 0)
        {
            DependencyObject node = pending.Pop();
            if (!seen.Add(node) || Theme.IsProbe(node))
            {
                continue;
            }
            if (node is AutoSuggestBox suggest)
            {
                suggest.RequestedTheme = to;
                ApplyPlaceholderResources(suggest, hint, hintDisabled);
            }
            else if (node is TextBox box)
            {
                box.RequestedTheme = to;
                if (hint is not null)
                {
                    box.PlaceholderForeground = hint;
                }
                ApplyPlaceholderResources(box, hint, hintDisabled);
            }
            else if (node is PasswordBox password)
            {
                password.RequestedTheme = to;
                ApplyPlaceholderResources(password, hint, hintDisabled);
            }
            else if (node is FrameworkElement { Name: "PlaceholderTextContentPresenter" } placeholder && hint is not null)
            {
                if (placeholder is ContentControl cc)
                {
                    cc.Foreground = hint;
                }
                else if (placeholder is TextBlock tb)
                {
                    tb.Foreground = hint;
                }
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                pending.Push(VisualTreeHelper.GetChild(node, i));
            }
            // Made but not in the tree yet (a pane never opened).
            switch (node)
            {
                case Panel { Children: var children }:
                    foreach (UIElement child in children)
                    {
                        pending.Push(child);
                    }
                    break;
                case Border { Child: DependencyObject child }:
                    pending.Push(child);
                    break;
                case ContentControl { Content: DependencyObject content }:
                    pending.Push(content);
                    break;
            }
        }
    }

    private static void ApplyPlaceholderResources(FrameworkElement control, Brush? hint, Brush? hintDisabled)
    {
        if (hint is not null)
        {
            control.Resources["TextControlPlaceholderForeground"] = hint;
            control.Resources["TextControlPlaceholderForegroundPointerOver"] = hint;
            control.Resources["TextControlPlaceholderForegroundFocused"] = hint;
        }
        if (hintDisabled is not null)
        {
            control.Resources["TextControlPlaceholderForegroundDisabled"] = hintDisabled;
        }
    }

    /// <summary>Where code-made parts may be: the window, what floats over it,
    /// and what is kept for later while not on screen.</summary>
    private IEnumerable<DependencyObject> ThemeRoots()
    {
        yield return Root;
        if (Root.XamlRoot is not null)
        {
            foreach (Microsoft.UI.Xaml.Controls.Primitives.Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
            {
                if (popup.Child is FrameworkElement child)
                {
                    child.RequestedTheme = Theme.Current;
                    yield return child;
                }
            }
        }
        if (_panel?.Content is DependencyObject panel)
        {
            yield return panel;
        }
        if (_infoFlyout?.Content is DependencyObject info)
        {
            yield return info;
        }
        if (_mediaWindow?.Content is DependencyObject mediaWindow)
        {
            yield return mediaWindow;
        }
        if (_lockScreen is not null)
        {
            yield return _lockScreen;
        }
    }

    private int _popupsThemed = -1;

    /// <summary>The open popups, in the theme on screen; cheap when nothing
    /// opened since the last look.</summary>
    /// <summary>Menus and flyouts open in the theme WinZap started in: only
    /// once the window has shown the other one do they need setting. Until
    /// then the check below (run on every layout pass) is skipped outright.</summary>
    private static readonly ElementTheme PopupTheme =
        Application.Current.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
    private bool _popupsNeedTheme;

    private long _lastPopupThemeCheck;

    private void ThemeOpenPopups()
    {
        bool changed = Theme.Current != PopupTheme;
        _popupsNeedTheme |= changed;
        if (!_popupsNeedTheme || Root.XamlRoot is null)
        {
            return;
        }
        long now = Environment.TickCount64;
        if (!changed && now - _lastPopupThemeCheck < 60)
        {
            return;
        }
        _lastPopupThemeCheck = now;
        IReadOnlyList<Microsoft.UI.Xaml.Controls.Primitives.Popup> open = VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot);
        if (open.Count == _popupsThemed && open.Count == 0)
        {
            return;
        }
        _popupsThemed = open.Count;
        foreach (Microsoft.UI.Xaml.Controls.Primitives.Popup popup in open)
        {
            if (popup.Child is UIElement child)
            {
                ThemePopup(child);
            }
        }
    }

    /// <summary>The flyout around <paramref name="content"/> in the theme on
    /// screen: its presenter's theme, acrylic and edge, set outright (a
    /// flyout kept between openings keeps the first theme's otherwise).</summary>
    private static void ThemeFlyoutSurface(FrameworkElement content)
    {
        for (DependencyObject? node = content; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FlyoutPresenter presenter)
            {
                presenter.RequestedTheme = Theme.Current;
                if (Res<Brush>("AcrylicBackgroundFillColorDefaultBrush") is Brush surface)
                {
                    presenter.Background = surface;
                }
                if (Res<Brush>("SurfaceStrokeColorFlyoutBrush") is Brush edge)
                {
                    presenter.BorderBrush = edge;
                }
                return;
            }
        }
    }

    /// <summary>A menu, flyout or dialog opened over the window takes its theme.</summary>
    private void ThemePopup(UIElement child)
    {
        if (child is FrameworkElement element && element.RequestedTheme != Theme.Current)
        {
            element.RequestedTheme = Theme.Current;
            ThemeStubbornControls(Theme.Current, element);
        }
    }

    /// <summary>The minimize, maximize and close buttons in the theme's colours.</summary>
    private void TitleBarFor(ElementTheme theme) => Theme.TitleBar(AppWindow, theme);

    // --- Settings > Chats > Theme -----------------------------------------------

    private static string ThemeLabel(string theme) => theme switch
    {
        "light" => Strings.T("Light"),
        "dark" => Strings.T("Dark"),
        _ => Strings.T("System default"),
    };

    /// <summary>WhatsApp's Theme box: Light, Dark or System default.</summary>
    private async Task ChooseThemeAsync()
    {
        var choices = new RadioButtons();
        (string Value, string Label)[] options = [("light", Strings.T("Light")), ("dark", Strings.T("Dark")), ("system", Strings.T("System default"))];
        foreach ((string _, string label) in options)
        {
            choices.Items.Add(label);
        }
        string current = _settings.Theme is "light" or "dark" ? _settings.Theme : "system";
        choices.SelectedIndex = Array.FindIndex(options, option => option.Value == current);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = Theme.Current,
            Title = Strings.T("Theme"),
            Content = choices,
            PrimaryButtonText = Strings.T("OK"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || choices.SelectedIndex < 0)
        {
            return;
        }
        _settings.Theme = options[choices.SelectedIndex].Value;
        _settings.Save();
        RefreshChatsPage();
        await SwitchThemeAsync(WantedTheme(), animate: true);
    }
}
