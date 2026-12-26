using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace WinZap;

/// <summary>
/// Cross-language spell checking in the message composer: checks text against
/// all selected Windows spell-check languages simultaneously, draws crisp red
/// wavy underlines over words rejected by every active language, and offers
/// merged multi-language suggestions on right-click.
/// </summary>
public sealed partial class MainWindow
{
    private CrossSpellChecker? _spellChecker;
    private Canvas? _spellCanvas;
    private Microsoft.UI.Xaml.Shapes.Path? _spellPath;
    private DispatcherTimer? _spellTimer;
    private ScrollViewer? _composerScroll;
    private bool _crossSpellActive;
    private string _lastSpellText = "";
    private List<SpellIssue> _spellIssues = [];
    private readonly List<(SpellIssue Issue, Rect Bounds)> _spellHitRects = [];

    private static readonly SolidColorBrush SpellSquiggleLight = new(ColorHelper.FromArgb(0xFF, 0xD1, 0x34, 0x38));
    private static readonly SolidColorBrush SpellSquiggleDark = new(ColorHelper.FromArgb(0xFF, 0xFF, 0x5A, 0x5F));

    private void StartSpellCheck()
    {
        _spellChecker = new CrossSpellChecker();

        _spellPath = new Microsoft.UI.Xaml.Shapes.Path
        {
            StrokeThickness = 1.25,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        };
        UpdateSpellBrush();

        _spellCanvas = new Canvas
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _spellCanvas.Children.Add(_spellPath);
        Grid.SetRow(_spellCanvas, Grid.GetRow(Composer));
        Grid.SetColumn(_spellCanvas, Grid.GetColumn(Composer));
        Canvas.SetZIndex(_spellCanvas, 5);
        ComposerArea.Children.Add(_spellCanvas);

        _spellTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _spellTimer.Tick += (_, _) =>
        {
            _spellTimer.Stop();
            RunSpellCheck();
        };

        Composer.TextChanged += (_, _) => ScheduleSpellCheck();
        Composer.SelectionChanged += (_, _) =>
        {
            if (_crossSpellActive && !string.IsNullOrEmpty(Composer.Text))
            {
                ScheduleSpellCheck();
            }
        };
        Composer.SizeChanged += (_, _) => RedrawSpellUnderlines();
        Composer.Loaded += (_, _) => AttachComposerScrollWatcher();
        Composer.ContextRequested += Composer_ContextRequested;
        AttachComposerScrollWatcher();

        Theme.Changed += UpdateSpellBrush;
        ReconfigureSpellCheck();
    }

    private void UpdateSpellBrush()
    {
        if (_spellPath is null)
        {
            return;
        }
        _spellPath.Stroke = Theme.Current == ElementTheme.Light ? SpellSquiggleLight : SpellSquiggleDark;
    }

    private void AttachComposerScrollWatcher()
    {
        if (_composerScroll is not null)
        {
            return;
        }
        if (Descendant<ScrollViewer>(Composer) is ScrollViewer scroller)
        {
            _composerScroll = scroller;
            scroller.ViewChanged += (_, _) => RedrawSpellUnderlines();
        }
    }

    private void ReconfigureSpellCheck()
    {
        if (_spellChecker is null)
        {
            Composer.IsSpellCheckEnabled = _settings.SpellCheck;
            return;
        }

        if (!_settings.SpellCheck)
        {
            _crossSpellActive = false;
            Composer.IsSpellCheckEnabled = false;
            ClearSpellUnderlines();
            return;
        }

        if (_spellChecker.IsReady)
        {
            _spellChecker.Configure(_settings.SpellCheckLanguages);
            if (_spellChecker.ActiveCount > 0)
            {
                _crossSpellActive = true;
                // Disable WinUI's single-language checker so only our cross-language squiggles show.
                Composer.IsSpellCheckEnabled = false;
                RunSpellCheck();
                return;
            }
        }

        // Graceful fallback to WinUI's built-in checker if Windows spell-check COM isn't available.
        _crossSpellActive = false;
        ClearSpellUnderlines();
        Composer.IsSpellCheckEnabled = _settings.SpellCheck;
    }

    private void ScheduleSpellCheck()
    {
        if (!_crossSpellActive || _spellTimer is null)
        {
            return;
        }
        string text = Composer.Text ?? "";
        if (string.IsNullOrWhiteSpace(text))
        {
            _spellTimer.Stop();
            ClearSpellUnderlines();
            return;
        }
        // Keep existing underlines steady while typing forward; clear immediately
        // if an earlier portion of the text was edited so stale indices don't shift.
        if (_spellIssues.Count > 0)
        {
            if (text.StartsWith(_lastSpellText, StringComparison.Ordinal))
            {
                RedrawSpellUnderlines();
            }
            else
            {
                ClearSpellUnderlines();
            }
        }
        _spellTimer.Stop();
        _spellTimer.Start();
    }

    private void ClearSpellUnderlines()
    {
        _lastSpellText = "";
        _spellIssues.Clear();
        _spellHitRects.Clear();
        if (_spellPath is not null)
        {
            _spellPath.Data = null;
        }
    }

    private void RunSpellCheck()
    {
        if (!_crossSpellActive || _spellChecker is null)
        {
            ClearSpellUnderlines();
            return;
        }
        string text = Composer.Text ?? "";
        if (string.IsNullOrWhiteSpace(text))
        {
            ClearSpellUnderlines();
            return;
        }
        int caret = Composer.SelectionLength == 0 ? Composer.SelectionStart : -1;
        _lastSpellText = text;
        _spellIssues = _spellChecker.Check(text, caret);
        RedrawSpellUnderlines();
    }

    private void RedrawSpellUnderlines()
    {
        _spellHitRects.Clear();
        if (_spellCanvas is null || _spellPath is null)
        {
            return;
        }
        string text = Composer.Text ?? "";
        if (!_crossSpellActive || _spellIssues.Count == 0 || text.Length == 0
            || Composer.Visibility != Visibility.Visible || Composer.ActualWidth <= 0)
        {
            _spellPath.Data = null;
            return;
        }

        AttachComposerScrollWatcher();
        ScrollContentPresenter? presenter = Descendant<ScrollContentPresenter>(Composer);
        if (presenter is null || presenter.ActualWidth <= 0 || presenter.ActualHeight <= 0)
        {
            _spellPath.Data = null;
            return;
        }

        GeneralTransform transform;
        try
        {
            transform = presenter.TransformToVisual(_spellCanvas);
        }
        catch (Exception)
        {
            return;
        }

        Rect clipRect = transform.TransformBounds(new Rect(0, 0, presenter.ActualWidth, presenter.ActualHeight));
        _spellCanvas.Clip = new RectangleGeometry { Rect = clipRect };

        var geometry = new PathGeometry();
        foreach (SpellIssue issue in _spellIssues)
        {
            if (issue.Start < 0 || issue.Length <= 0 || issue.Start + issue.Length > text.Length)
            {
                continue;
            }
            AddIssueGeometry(geometry, issue, transform, clipRect);
        }
        _spellPath.Data = geometry.Figures.Count > 0 ? geometry : null;
    }

    private void AddIssueGeometry(PathGeometry geometry, SpellIssue issue, GeneralTransform transform, Rect clipRect)
    {
        int start = issue.Start;
        int last = issue.Start + issue.Length - 1;
        Rect rStart = Composer.GetRectFromCharacterIndex(start, trailingEdge: false);
        Rect rEnd = Composer.GetRectFromCharacterIndex(last, trailingEdge: true);

        if (Math.Abs(rStart.Top - rEnd.Top) < 4)
        {
            AddWaveSegment(geometry, issue, rStart, rEnd, transform, clipRect);
            return;
        }

        // Word wrapped across multiple lines: emit one wave segment per visual line.
        int segStart = start;
        Rect segFirst = rStart;
        Rect segPrev = Composer.GetRectFromCharacterIndex(start, trailingEdge: true);
        for (int idx = start + 1; idx <= last; idx++)
        {
            Rect curLead = Composer.GetRectFromCharacterIndex(idx, trailingEdge: false);
            Rect curTrail = Composer.GetRectFromCharacterIndex(idx, trailingEdge: true);
            if (Math.Abs(curLead.Top - segFirst.Top) >= 4)
            {
                AddWaveSegment(geometry, issue, segFirst, segPrev, transform, clipRect);
                segStart = idx;
                segFirst = curLead;
            }
            segPrev = curTrail;
        }
        if (segStart <= last)
        {
            AddWaveSegment(geometry, issue, segFirst, segPrev, transform, clipRect);
        }
    }

    private void AddWaveSegment(PathGeometry geometry, SpellIssue issue, Rect leadRect, Rect trailRect, GeneralTransform transform, Rect clipRect)
    {
        Point topLeft = transform.TransformPoint(new Point(leadRect.Left, leadRect.Top));
        Point bottomRight = transform.TransformPoint(new Point(trailRect.Left, trailRect.Bottom));
        double width = bottomRight.X - topLeft.X;
        if (width < 2)
        {
            return;
        }
        double y = bottomRight.Y - 1.0;
        if (y < clipRect.Top - 4 || topLeft.Y > clipRect.Bottom + 4)
        {
            return;
        }

        // Build a crisp red zig-zag wave matching Windows' spell-check squiggle.
        const double step = 2.4;
        const double amp = 1.25;
        var figure = new PathFigure
        {
            StartPoint = new Point(topLeft.X, y),
            IsClosed = false,
            IsFilled = false,
        };
        var poly = new PolyLineSegment();
        bool up = true;
        for (double x = topLeft.X + step; x < bottomRight.X; x += step)
        {
            poly.Points.Add(new Point(x, up ? y - amp : y + amp));
            up = !up;
        }
        poly.Points.Add(new Point(bottomRight.X, y));
        figure.Segments.Add(poly);
        geometry.Figures.Add(figure);

        _spellHitRects.Add((issue, new Rect(topLeft.X, topLeft.Y, width, Math.Max(16, bottomRight.Y - topLeft.Y + 3))));
    }

    private void Composer_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (!_crossSpellActive || _spellChecker is null || _spellCanvas is null || _spellIssues.Count == 0)
        {
            return;
        }

        SpellIssue? hit = null;
        Point? showAt = null;
        if (args.TryGetPosition(_spellCanvas, out Point pt))
        {
            showAt = pt;
            foreach ((SpellIssue issue, Rect rect) in _spellHitRects)
            {
                if (pt.X >= rect.Left - 2 && pt.X <= rect.Right + 2
                    && pt.Y >= rect.Top - 3 && pt.Y <= rect.Bottom + 5)
                {
                    hit = issue;
                    break;
                }
            }
        }
        else
        {
            int caret = Composer.SelectionStart;
            foreach (SpellIssue issue in _spellIssues)
            {
                if (caret >= issue.Start && caret <= issue.Start + issue.Length)
                {
                    hit = issue;
                    break;
                }
            }
        }

        if (hit is not SpellIssue target)
        {
            return;
        }

        args.Handled = true;
        string text = Composer.Text ?? "";
        List<string> suggestions = _spellChecker.Suggest(target.Word, text, maxCount: 6);

        var menu = WindowMenu();
        if (suggestions.Count > 0)
        {
            foreach (string suggestion in suggestions)
            {
                string picked = suggestion;
                var item = new MenuFlyoutItem
                {
                    Text = picked,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                };
                item.Click += (_, _) => ReplaceMisspelledWord(target, picked);
                menu.Items.Add(item);
            }
        }
        else
        {
            menu.Items.Add(new MenuFlyoutItem { Text = Strings.T("No suggestions"), IsEnabled = false });
        }

        menu.Items.Add(new MenuFlyoutSeparator());

        var ignoreItem = new MenuFlyoutItem { Text = Strings.T("Ignore") };
        ignoreItem.Click += (_, _) =>
        {
            _spellChecker.Ignore(target.Word);
            RunSpellCheck();
        };
        menu.Items.Add(ignoreItem);

        var addItem = new MenuFlyoutItem { Text = Strings.T("Add to dictionary") };
        addItem.Click += (_, _) =>
        {
            _spellChecker.AddToDictionary(target.Word);
            RunSpellCheck();
        };
        menu.Items.Add(addItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        bool hasSelection = Composer.SelectionLength > 0;
        var cutItem = new MenuFlyoutItem { Text = Strings.T("Cut"), IsEnabled = hasSelection };
        cutItem.Click += (_, _) =>
        {
            if (Composer.SelectionLength > 0)
            {
                CopyToClipboard(Composer.SelectedText ?? "");
                string current = Composer.Text ?? "";
                int selStart = Math.Clamp(Composer.SelectionStart, 0, current.Length);
                int selLen = Math.Clamp(Composer.SelectionLength, 0, current.Length - selStart);
                Composer.Text = current.Remove(selStart, selLen);
                Composer.SelectionStart = selStart;
                Composer.SelectionLength = 0;
            }
        };
        menu.Items.Add(cutItem);

        var copyItem = new MenuFlyoutItem { Text = Strings.T("Copy"), IsEnabled = hasSelection };
        copyItem.Click += (_, _) =>
        {
            if (Composer.SelectionLength > 0)
            {
                CopyToClipboard(Composer.SelectedText ?? "");
            }
        };
        menu.Items.Add(copyItem);

        var pasteItem = new MenuFlyoutItem { Text = Strings.T("Paste") };
        pasteItem.Click += async (_, _) =>
        {
            try
            {
                DataPackageView view = Clipboard.GetContent();
                if (view.Contains(StandardDataFormats.Text))
                {
                    string pasted = await view.GetTextAsync() ?? "";
                    string current = Composer.Text ?? "";
                    int selStart = Math.Clamp(Composer.SelectionStart, 0, current.Length);
                    int selLen = Math.Clamp(Composer.SelectionLength, 0, current.Length - selStart);
                    Composer.Text = current.Remove(selStart, selLen).Insert(selStart, pasted);
                    Composer.SelectionStart = selStart + pasted.Length;
                    Composer.SelectionLength = 0;
                }
            }
            catch (Exception)
            {
            }
        };
        menu.Items.Add(pasteItem);

        var selectAllItem = new MenuFlyoutItem { Text = Strings.T("Select all"), IsEnabled = text.Length > 0 };
        selectAllItem.Click += (_, _) => Composer.SelectAll();
        menu.Items.Add(selectAllItem);

        if (showAt is Point p)
        {
            menu.ShowAt(_spellCanvas, new FlyoutShowOptions { Position = p });
        }
        else
        {
            menu.ShowAt(Composer);
        }
    }

    private void ReplaceMisspelledWord(SpellIssue issue, string replacement)
    {
        string text = Composer.Text ?? "";
        if (issue.Start < 0 || issue.Start + issue.Length > text.Length)
        {
            return;
        }
        Composer.Text = text[..issue.Start] + replacement + text[(issue.Start + issue.Length)..];
        Composer.SelectionStart = issue.Start + replacement.Length;
        Composer.SelectionLength = 0;
        Composer.Focus(FocusState.Programmatic);
        RunSpellCheck();
    }

    private static void CopyToClipboard(string text)
    {
        try
        {
            var pkg = new DataPackage();
            pkg.SetText(text);
            Clipboard.SetContent(pkg);
        }
        catch (Exception)
        {
        }
    }

    // --- which languages, in Settings ---------------------------------------------

    /// <summary>Windows' own page for languages was opened from Settings: they
    /// are looked for again when WinZap is back in front.</summary>
    private bool _languagesAsked;

    private bool Checks(string language) => _settings.SpellCheckLanguages.Count == 0
        || _settings.SpellCheckLanguages.Any(tag => CrossSpellChecker.PrimarySubtag(tag).Equals(language, StringComparison.OrdinalIgnoreCase));

    /// <summary>The languages as chips, each once whichever countries it is
    /// installed for.</summary>
    private FrameworkElement SpellLanguagesRow(SettingsPage page)
    {
        var row = new FlowRow { MaxWidth = 330 };
        Button add = SettingsPage.Word(Strings.T("Add a language…"), () =>
        {
            _languagesAsked = true;
            _ = Launcher.LaunchUriAsync(new Uri("ms-settings:regionlanguage"));
        });
        ToolTipService.SetToolTip(add, Strings.T("In Windows, add the language with its \"Basic typing\""));
        var chips = new List<(string Key, Chip Chip)>();
        SettingRow made = page.Row("spelllanguages", row);
        page.Follow(() =>
        {
            _spellChecker ??= new CrossSpellChecker();
            IReadOnlyList<(string Key, string Name, string Tag)> languages = _spellChecker.Languages;
            bool other = !languages.Select(language => language.Key).SequenceEqual(chips.Select(chip => chip.Key));
            if (other || row.Children.Count == 0)
            {
                chips.Clear();
                row.Children.Clear();
                foreach ((string key, string name, string tag) in languages)
                {
                    var chip = new Chip(name, () =>
                    {
                        CheckLanguage(key, !Checks(key));
                        page.Changed();
                    });
                    chip.View.Margin = new Thickness(0, 0, 0, 4);
                    chips.Add((key, chip));
                    row.Children.Add(chip.View);
                }
                row.Children.Add(add);
            }
            foreach ((string key, Chip chip) in chips)
            {
                chip.Set(Checks(key), still: other);
            }
            made.Able = _settings.SpellCheck;
        });
        return made.View;
    }

    /// <summary>A language is checked too, or no longer; the last one stays.</summary>
    private void CheckLanguage(string language, bool on)
    {
        if (_spellChecker is null)
        {
            return;
        }
        List<(string Key, string Name, string Tag)> wanted = _spellChecker.Languages.Where(each => each.Key == language ? on : Checks(each.Key)).ToList();
        if (wanted.Count == 0)
        {
            return;
        }
        // A country's own words, if it was one that was chosen before.
        List<string> before = _settings.SpellCheckLanguages;
        _settings.SpellCheckLanguages = wanted.Count == _spellChecker.Languages.Count && before.Count == 0
            ? new()
            : wanted.SelectMany(each => before.Where(tag => CrossSpellChecker.PrimarySubtag(tag).Equals(each.Key, StringComparison.OrdinalIgnoreCase)) is var kept && kept.Any()
                ? kept : new[] { each.Tag }).ToList();
        ReconfigureSpellCheck();
    }

    /// <summary>Back from Windows' page for languages: what is there now.</summary>
    private void LookForLanguages()
    {
        if (_languagesAsked)
        {
            _languagesAsked = false;
            _spellChecker?.Reload();
            ReconfigureSpellCheck();
            SettingsChanged();
        }
    }
}
