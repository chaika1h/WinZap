using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace WinZap;

/// <summary>
/// A poll being made: its question, its options (another place for one comes
/// as the last is filled), and whether more than one of them can be ticked.
/// The marks before the options are what the poll will have: round for one
/// answer, square for several.
/// </summary>
internal sealed class PollMaker
{
    /// <summary>What WhatsApp takes.</summary>
    private const int Most = 12, LongestOption = 100, LongestQuestion = 255;

    private readonly Action _changed;
    private readonly TextBox _question;
    private readonly TextBlock _count;
    private readonly StackPanel _rows = new() { Spacing = 7 };
    private readonly List<Option> _options = new();
    private readonly ToggleSwitch _many;

    public StackPanel View { get; }

    public TextBox First => _question;

    public string Question => _question.Text.Trim();

    public bool Many => _many.IsOn;

    public List<string> Options => _options.Select(option => option.Words).Where(words => words.Length > 0).ToList();

    /// <param name="changed">Told of every change (<see cref="Lacks"/>).</param>
    public PollMaker(Action changed)
    {
        _changed = changed;
        _question = new TextBox { PlaceholderText = Strings.T("What would you like to ask?"), MaxLength = LongestQuestion };
        AutomationProperties.SetName(_question, Strings.T("Question"));
        var nothing = new Grid();
        Border field = PanelSearch.Field(_question, first: nothing);
        nothing.Margin = new Thickness(12, 0, 0, 0);
        field.Height = double.NaN;
        field.MinHeight = 64;
        _question.FontSize = 16;
        _question.TextWrapping = TextWrapping.Wrap;
        _question.VerticalAlignment = VerticalAlignment.Top;
        _question.Padding = new Thickness(0, 10, 4, 10);
        _question.TextChanged += (_, _) => _changed();
        _question.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is VirtualKey.Enter or VirtualKey.Down)
            {
                args.Handled = true;
                Go(0);
            }
        };

        TextBlock title = InfoPieces.Words(Strings.T("Options"), 13, strong: true);
        _count = InfoPieces.Words("", 13, second: true);
        Grid head = InfoPieces.TwoEnds(8, title, _count);
        head.Height = 40;
        head.Margin = new Thickness(0, 4, 0, 0);

        _many = new ToggleSwitch { IsOn = true, OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        TextBlock many = InfoPieces.Words(Strings.T("Allow more than one answer"), 14);
        AutomationProperties.SetName(_many, many.Text);
        _many.Toggled += (_, _) =>
        {
            foreach (Option option in _options)
            {
                option.Square(_many.IsOn);
            }
        };
        Grid last = InfoPieces.TwoEnds(16, many, _many);
        last.MinHeight = 40;
        last.Margin = new Thickness(0, 10, 0, 0);

        View = new StackPanel { Children = { field, head, _rows, last } };
        Add();
        Add();
        Fill();
    }

    /// <summary>What is missing before it can be sent, in a few words.</summary>
    public string Lacks()
    {
        List<string> options = Options;
        return Question.Length == 0 ? Strings.T("Write your question first")
            : options.Count < 2 ? Strings.T("Write at least two options")
            : options.Distinct(StringComparer.CurrentCultureIgnoreCase).Count() < options.Count ? Strings.T("The same option is listed twice")
            : "";
    }

    private Option Add(int at = -1, string words = "")
    {
        Option option = null!;
        option = new Option(LongestOption, () => Remove(option)) { Text = words };
        option.Square(_many.IsOn);
        option.Box.TextChanged += (_, _) => Changed();
        option.Box.PreviewKeyDown += (_, args) =>
        {
            int index = _options.IndexOf(option);
            switch (args.Key)
            {
                case VirtualKey.Enter:
                case VirtualKey.Down:
                    args.Handled = true;
                    Go(index + 1);
                    break;
                case VirtualKey.Up:
                    args.Handled = true;
                    Go(index - 1);
                    break;
                // At the start of one with nothing in it: back to the one before.
                case VirtualKey.Back when option.Box.Text.Length == 0 && index > 0:
                    args.Handled = true;
                    if (_options.Count > 2)
                    {
                        Remove(option);
                    }
                    Go(index - 1);
                    break;
            }
        };
        option.Box.Paste += (_, args) => _ = PasteAsync(option, args);
        at = at < 0 ? _options.Count : at;
        _options.Insert(at, option);
        _rows.Children.Insert(at, option.View);
        return option;
    }

    private void Remove(Option option)
    {
        int index = _options.IndexOf(option);
        if (index < 0)
        {
            return;
        }
        _options.RemoveAt(index);
        _rows.Children.RemoveAt(index);
        while (_options.Count < 2)
        {
            Add();
        }
        Changed();
    }

    /// <summary>To an option; above the first is the question.</summary>
    private void Go(int index)
    {
        TextBox box = index < 0 ? _question : _options[Math.Min(index, _options.Count - 1)].Box;
        box.Focus(FocusState.Keyboard);
        box.SelectionStart = box.Text.Length;
    }

    /// <summary>A list pasted into one: each of its lines is an option, without
    /// its number or dash.</summary>
    private async Task PasteAsync(Option option, TextControlPasteEventArgs args)
    {
        DataPackageView given = Clipboard.GetContent();
        if (!given.Contains(StandardDataFormats.Text))
        {
            return;
        }
        args.Handled = true;
        string text;
        try
        {
            text = await given.GetTextAsync();
        }
        catch (Exception)
        {
            // Another app holds the clipboard.
            return;
        }
        List<string> lines = Lines(text);
        if (lines.Count < 2)
        {
            string line = lines.Count == 1 ? lines[0] : "";
            int room = LongestOption - option.Box.Text.Length + option.Box.SelectionLength;
            option.Box.SelectedText = line.Length > room ? line[..room] : line;
            option.Box.Select(option.Box.SelectionStart + option.Box.SelectionLength, 0);
            return;
        }
        int at = _options.IndexOf(option);
        if (option.Words.Length > 0)
        {
            at++;
        }
        else
        {
            _options.RemoveAt(at);
            _rows.Children.RemoveAt(at);
        }
        foreach (string line in lines)
        {
            // Empty ones give up their place.
            if (_options.Count >= Most && _options.FindLastIndex(other => other.Words.Length == 0) is var empty and >= 0)
            {
                _options.RemoveAt(empty);
                _rows.Children.RemoveAt(empty);
                at = Math.Min(at, _options.Count);
            }
            if (_options.Count >= Most)
            {
                break;
            }
            Add(at++, line.Length > LongestOption ? line[..LongestOption] : line);
        }
        Changed();
        Go(at - 1);
    }

    /// <summary>The lines of a list, bare: "- tea", "2. coffee".</summary>
    internal static List<string> Lines(string text) =>
        text.Split('\n').Select(line => System.Text.RegularExpressions.Regex.Replace(line.Trim(), @"^(?:[-•*]|\d{1,2}[.)])\s+", "")).Where(line => line.Length > 0).ToList();

    private void Changed()
    {
        if (_options.Count < Most && _options[^1].Words.Length > 0)
        {
            Motion.FadeIn(Add().View);
        }
        Fill();
        _changed();
    }

    private void Fill()
    {
        var before = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        int filled = 0;
        for (int index = 0; index < _options.Count; index++)
        {
            Option option = _options[index];
            option.Named(Strings.F($"Option {index + 1}"), index > 1 && index == _options.Count - 1 ? Strings.T("Add another option") : null);
            option.Twice(option.Words.Length > 0 && !before.Add(option.Words));
            filled += option.Words.Length > 0 ? 1 : 0;
        }
        _count.Text = $"{filled} / {Most}";
    }

    /// <summary>One option: its mark, its words, and that it is there already.</summary>
    private sealed class Option
    {
        private readonly Border _mark;
        private readonly TextBlock _twice;

        public StackPanel View { get; }

        public TextBox Box { get; }

        public string Words => Box.Text.Trim();

        public string Text
        {
            init => Box.Text = value;
        }

        public Option(int longest, Action remove)
        {
            Box = new TextBox { MaxLength = longest };
            _mark = new Border { Width = 16, Height = 16, BorderThickness = new Thickness(1.5), BorderBrush = Theme.Brush("TextFillColorSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };
            _twice = InfoPieces.Words(Strings.T("This option is already there"), 12.5);
            _twice.Foreground = InfoPieces.Danger;
            _twice.Margin = new Thickness(2, 0, 2, 0);
            _twice.Visibility = Visibility.Collapsed;
            View = new StackPanel { Spacing = 5, Children = { PanelSearch.Field(Box, first: _mark, cleared: (Strings.T("Delete this option"), remove)), _twice } };
        }

        public void Square(bool on) => _mark.CornerRadius = new CornerRadius(on ? 4 : 8);

        public void Named(string name, string? hint)
        {
            Box.PlaceholderText = hint ?? name;
            AutomationProperties.SetName(Box, name);
        }

        public void Twice(bool on) => _twice.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }
}
