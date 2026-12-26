using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace WinZap;

/// <summary>"@" in a message box that isn't the chat's own: the send
/// screen's caption, a thread's answer. In a group its people come up over the
/// words as they are typed, as over the chat's (MainWindow.EmojiSuggest.cs).</summary>
public sealed partial class MainWindow
{
    private sealed class MentionPicker
    {
        private readonly MainWindow _window;
        private readonly TextBox _box;
        private readonly Func<ChatItem?> _chat;
        private readonly Func<List<(string Label, string Id)>?> _picked;
        private readonly SuggestList _list;
        private List<(string Id, string Name, string Number)> _found = new();
        private (int Start, int End)? _at;
        private int _dismissed = -1;

        /// <param name="chat">Whose people may be named.</param>
        /// <param name="picked">Where those picked are kept, to be sent as
        /// mentions; null while nobody can be named.</param>
        public MentionPicker(MainWindow window, TextBox box, Func<ChatItem?> chat, Func<List<(string Label, string Id)>?> picked)
        {
            _window = window;
            _box = box;
            _chat = chat;
            _picked = picked;
            _list = new SuggestList(_ => Pick());
            box.TextChanged += (_, _) => Look();
            box.SelectionChanged += (_, _) => Look();
            box.LostFocus += (_, _) => window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                // A click on a row may take the focus first.
                if (box.FocusState == FocusState.Unfocused && !_list.Pressed)
                {
                    Hide();
                }
            });
        }

        /// <summary>The list itself, for whoever lays the box out.</summary>
        public Border Card => _list.Card;

        public bool Open => _list.Open;

        /// <summary>The group's people asked for, to be here once an "@" is typed.</summary>
        public void Prepare()
        {
            if (_chat() is { IsGroup: true } group && !_window._mentionMembers.ContainsKey(group.Id) && _window._mentionAsked.Add(group.Id))
            {
                Engine.MentionMembers(group.Id);
            }
        }

        public void Hide()
        {
            _list.Hide();
            _at = null;
            _found = new();
        }

        /// <summary>Put away, and not offered again for the same "@".</summary>
        public void Dismiss()
        {
            _dismissed = _at?.Start ?? -1;
            Hide();
        }

        /// <summary>The keys that are the list's while it is open.</summary>
        public bool Key(VirtualKey key)
        {
            if (!Open)
            {
                return false;
            }
            switch (key)
            {
                case VirtualKey.Down or VirtualKey.Up:
                    _list.Move(key == VirtualKey.Down ? 1 : -1);
                    return true;
                case VirtualKey.Enter or VirtualKey.Tab:
                    Pick();
                    return true;
                case VirtualKey.Escape:
                    Dismiss();
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Who may be meant by what is typed after an "@"; again
        /// when the group's people come.</summary>
        public void Look()
        {
            if (_chat() is not { IsGroup: true } group || _picked() is not { } picked)
            {
                Hide();
                return;
            }
            string text = _box.Text;
            int caret = _box.SelectionLength == 0 ? _box.SelectionStart : -1;
            (int Start, string Query)? mention = ActiveMention(text, caret);
            if (mention is (int pickedAt, _) && AlreadyPicked(text, pickedAt, picked))
            {
                mention = null;
            }
            if (_dismissed >= 0 && mention?.Start != _dismissed)
            {
                _dismissed = -1;
            }
            if (mention is not (int at, string who) || at == _dismissed
                || _window.MatchMentionMembers(group, who) is not { Count: > 0 } people)
            {
                Hide();
                return;
            }
            _found = people;
            _at = (at, caret);
            _list.Show("people", people.ConvertAll(person => person.Id), row => _window.MentionRow(group, people[row], who), _box, at);
        }

        private void Pick()
        {
            if (_at is not (int start, int end) || _list.Selected >= _found.Count || _picked() is not { } picked)
            {
                return;
            }
            (string id, string name, _) = _found[_list.Selected];
            string label = name.TrimStart('~');
            string text = _box.Text;
            end = Math.Clamp(end, start, text.Length);
            Hide();
            picked.RemoveAll(mention => mention.Id == id);
            picked.Add((label, id));
            string inserted = "@" + label + " ";
            _box.Text = text[..start] + inserted + text[end..];
            _box.SelectionStart = start + inserted.Length;
            _box.SelectionLength = 0;
            _box.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>Whether Enter, pressed in a message box, sends: by itself or,
    /// with "Enter is send" off, with Ctrl. Shift+Enter is always a new line.</summary>
    private bool EnterMeansSend() => IsDown(VirtualKey.Control) || (_settings.EnterSends && !IsDown(VirtualKey.Shift));

    private static bool IsDown(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource
        .GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
}
