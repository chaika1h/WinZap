using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace WinZap;

/// <summary>
/// A chat's security code: sixty digits that are the same on both sides when
/// nobody sits between them, in twelve groups of five as WhatsApp writes them,
/// to be held against those on the other person's phone. The engine makes them
/// from the keys everybody's devices have now, which takes a moment: the place
/// for them is there from the start, so nothing moves when they come.
/// </summary>
internal sealed class SecurityCodeWindow
{
    private const int Groups = 12, Across = 4, GroupLength = 5;

    private readonly string _chat, _name;
    private readonly TextBlock[] _digits = new TextBlock[Groups];
    private readonly Grid _code;
    private readonly TextBlock _why;
    private readonly ProgressRing _ring;
    private readonly TextBlock _deedWords;
    private readonly Button _deed;
    private readonly DispatcherTimer _said = new() { Interval = TimeSpan.FromMilliseconds(1600) };
    private string _digitsShown = "";

    public SecurityCodeWindow(string chat, string name)
    {
        _chat = chat;
        _name = name;

        TextBlock what = InfoPieces.Words(
            Strings.F($"{name} finds the same numbers on their phone, in your chat's info under Encryption. Compare them side by side, or read them out in a call: if they are the same, only the two of you can read your messages and hear your calls."),
            13.5, second: true);
        what.TextWrapping = TextWrapping.Wrap;
        what.TextTrimming = TextTrimming.None;

        _code = new Grid { RowSpacing = 10, VerticalAlignment = VerticalAlignment.Center };
        for (int column = 0; column < Across; column++)
        {
            _code.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (int at = 0; at < Groups; at++)
        {
            if (at % Across == 0)
            {
                _code.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            TextBlock group = InfoPieces.Words("", 20);
            group.HorizontalAlignment = HorizontalAlignment.Center;
            // Each digit as wide as the next, so the groups stand in columns.
            Typography.SetNumeralAlignment(group, FontNumeralAlignment.Tabular);
            Grid.SetRow(group, at / Across);
            Grid.SetColumn(group, at % Across);
            _digits[at] = group;
            _code.Children.Add(group);
        }

        _why = InfoPieces.Words("", 13.5, second: true);
        _why.TextWrapping = TextWrapping.Wrap;
        _why.TextTrimming = TextTrimming.None;
        _why.TextAlignment = TextAlignment.Center;
        _why.HorizontalAlignment = HorizontalAlignment.Center;
        _why.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_why, AutomationLiveSetting.Polite);
        _ring = new ProgressRing { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Border card = InfoPieces.Card(new Thickness(12, 0, 12, 0));
        card.Height = 136;
        card.Child = new Grid { Children = { _code, _why, _ring } };

        _deedWords = InfoPieces.Words(Strings.T("Copy"), 13);
        _deed = InfoPieces.Small(_deedWords, Do);
        _deed.HorizontalAlignment = HorizontalAlignment.Center;
        _said.Tick += (_, _) =>
        {
            _said.Stop();
            Name();
        };

        View = new StackPanel { Spacing = 14, Children = { what, card, _deed } };
    }

    public FrameworkElement View { get; }

    /// <summary>Asks the engine for the code, a new one in place of what is shown.</summary>
    public void Ask()
    {
        _ring.IsActive = true;
        Show("", "");
        _deed.IsEnabled = false;
        Engine.GetSecurityCode(_chat);
    }

    /// <summary>The "security_code" event.</summary>
    public void Take(JsonElement json)
    {
        if (json.GetProperty("chat").GetString() != _chat)
        {
            return;
        }
        string code = json.GetProperty("code").GetString() ?? "";
        _ring.IsActive = false;
        _deed.IsEnabled = true;
        Show(code.Length == Groups * GroupLength ? code : "", json.GetProperty("why").GetString() switch
        {
            "offline" => Strings.T("Not connected. Try again once WinZap is online."),
            "business" => Strings.F($"Meta answers messages for {_name}, so there is no code to compare."),
            _ => Strings.T("The code couldn't be created right now: WhatsApp didn't provide the keys of all your devices and theirs."),
        });
        Motion.FadeIn(_digitsShown.Length > 0 ? _code : _why, 0.3);
    }

    /// <summary>Somebody's keys changed: the code on screen isn't theirs any more.</summary>
    public void Changed(string chat)
    {
        if (chat == _chat && !_ring.IsActive)
        {
            Ask();
        }
    }

    private void Show(string code, string why)
    {
        _digitsShown = code;
        var groups = new List<string>(Groups);
        for (int at = 0; at < Groups; at++)
        {
            string group = code.Length > 0 ? code.Substring(at * GroupLength, GroupLength) : "";
            _digits[at].Text = group;
            groups.Add(group);
        }
        AutomationProperties.SetName(_code, string.Join(' ', groups).Trim());
        _code.Visibility = code.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _why.Text = code.Length > 0 ? "" : why;
        _said.Stop();
        Name();
    }

    private void Name() => _deedWords.Text = _digitsShown.Length > 0 || _ring.IsActive ? Strings.T("Copy") : Strings.T("Try again");

    /// <summary>Copies the code as it is written here, or asks again when there is none.</summary>
    private void Do()
    {
        if (_digitsShown.Length == 0)
        {
            Ask();
            return;
        }
        Ui.CopyText(string.Join(Environment.NewLine, _digits.Select(group => group.Text).Chunk(Across).Select(row => string.Join(' ', row))));
        _deedWords.Text = Strings.T("Copied");
        Motion.FadeIn(_deedWords, 0.3);
        _said.Stop();
        _said.Start();
    }
}
