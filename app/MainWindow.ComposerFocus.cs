using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace WinZap;

/// <summary>
/// Keeps the message composer ready for typing, as in WhatsApp Desktop:
/// clicking around menus, popups, panels, or chrome buttons returns the
/// blinking caret to the composer automatically, and starting to type
/// (or pressing Ctrl+V / Backspace) while a chat is open routes straight
/// into the composer whenever no other text box or modal owns focus.
/// </summary>
public sealed partial class MainWindow
{
    private readonly ConditionalWeakTable<Popup, object> _watchedPopupCloses = new();
    private bool _composerFocusPending;

    private void InitComposerFocus()
    {
        Root.CharacterReceived += Root_CharacterReceived;
        Root.PreviewKeyDown += Root_PreviewKeyDown;
        Root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Root_PointerReleased), true);
    }

    /// <summary>Watches a non-tooltip popup (menu, flyout, dialog) so the
    /// composer regains its blinking caret as soon as it closes.</summary>
    private void WatchPopupForComposerFocus(Popup popup)
    {
        if (popup.Child is null or ToolTip || _watchedPopupCloses.TryGetValue(popup, out _))
        {
            return;
        }
        _watchedPopupCloses.Add(popup, new object());
        popup.Closed += (_, _) => ScheduleComposerFocusRestore();
    }

    /// <summary>Queues a low-priority focus restore to the composer so it runs
    /// after WinUI's own click, selection, and popup-close focus transitions.</summary>
    private void ScheduleComposerFocusRestore()
    {
        if (_composerFocusPending || Motion.OnceGone(RestoreComposerFocusIfIdle))
        {
            return;
        }
        _composerFocusPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, RestoreComposerFocusIfIdle);
    }

    private void RestoreComposerFocusIfIdle()
    {
        _composerFocusPending = false;
        if (!CanAutoFocusComposer()
            || IsComposerFocused()
            || IsOtherTextInputFocused()
            || HasActiveTextSelection())
        {
            return;
        }
        Composer.Focus(FocusState.Programmatic);
    }

    /// <summary>The chat closing, the focus in it goes to its section in the
    /// left bar. Hidden with the focus in it, WinUI hands it on there by
    /// itself, but after a key (Esc) with the keyboard's frame drawn around
    /// the section. Someone going around with the keyboard, not just typing,
    /// is left that frame.</summary>
    private void LeaveChatFocus()
    {
        if (Root.XamlRoot is not XamlRoot xamlRoot
            || FocusManager.GetFocusedElement(xamlRoot) is not DependencyObject focused
            || !IsInside(focused, ConversationView)
            || (focused is UIElement { FocusState: FocusState.Keyboard } && !IsTextInput(focused)))
        {
            return;
        }
        (_nav.SelectedItem as Control)?.Focus(FocusState.Pointer);
    }

    private bool CanAutoFocusComposer() =>
        _windowActive
        && _open is not null
        && !_locked
        && !_viewerOpen
        && !_pictureViewOpen
        && !_selecting
        && !_recordingActive
        && !_quickSwitchOpen
        && !_sendToPickerOpen
        && !_panelOpen
        && _sendScreen is null
        && _stickerFor is null
        && _mediaWindow is not { IsOpen: true }
        && _nav is { Visibility: Visibility.Visible }
        && ChatView.Visibility == Visibility.Visible
        && ChatColumn.Visibility == Visibility.Visible
        && ConversationView.Visibility == Visibility.Visible
        && ComposerArea.Visibility == Visibility.Visible
        && Composer.Visibility == Visibility.Visible
        && Composer.IsEnabled
        && Composer.IsLoaded
        && !HasBlockingPopup();

    private bool HasBlockingPopup()
    {
        if (Root.XamlRoot is not XamlRoot xamlRoot)
        {
            return true;
        }
        foreach (Popup popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is not null and not ToolTip)
            {
                return true;
            }
        }
        return false;
    }

    private bool IsComposerFocused() => Composer.FocusState != FocusState.Unfocused;

    private bool IsOtherTextInputFocused() =>
        Root.XamlRoot is XamlRoot xamlRoot
        && FocusManager.GetFocusedElement(xamlRoot) is DependencyObject focused
        && !IsInside(focused, Composer)
        && IsTextInput(focused);

    private bool HasActiveTextSelection() =>
        Root.XamlRoot is XamlRoot xamlRoot
        && FocusManager.GetFocusedElement(xamlRoot) switch
        {
            TextBlock tb => tb.SelectedText.Length > 0,
            RichTextBlock rtb => rtb.SelectedText.Length > 0,
            _ => false,
        };

    private static bool IsTextInput(DependencyObject? node)
    {
        for (; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is TextBox or RichEditBox or PasswordBox or AutoSuggestBox or NumberBox)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsStatefulInputControl(DependencyObject? node)
    {
        for (; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ComboBox or Slider or DatePicker or TimePicker or CalendarDatePicker)
            {
                return true;
            }
        }
        return false;
    }

    private bool ShouldKeepClickFocus(DependencyObject source)
    {
        if ((_recentSearches is { Visibility: Visibility.Visible } && IsInside(source, _recentSearches))
            || (_searchResults is { Visibility: Visibility.Visible } && IsInside(source, _searchResults))
            || (_findBar is { Visibility: Visibility.Visible } && IsInside(source, _findBar))
            || (_detailsPanel is { Visibility: Visibility.Visible } && IsInside(source, _detailsPanel))
            || (_mediaPane is { Visibility: Visibility.Visible } && IsInside(source, _mediaPane))
            || (_starredPane is { Visibility: Visibility.Visible } && IsInside(source, _starredPane))
            || (_threadPane is { Visibility: Visibility.Visible } && IsInside(source, _threadPane)))
        {
            return true;
        }
        for (DependencyObject? node = source; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            switch (node)
            {
                case TextBox or RichEditBox or PasswordBox or AutoSuggestBox or NumberBox:
                case TextBlock { IsTextSelectionEnabled: true } or RichTextBlock { IsTextSelectionEnabled: true }:
                case ComboBox or Slider or ToggleSwitch or DatePicker or TimePicker or CalendarDatePicker or ScrollBar:
                    return true;
            }
        }
        return false;
    }

    private void Root_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (args.GetCurrentPoint(null).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonReleased)
        {
            return;
        }
        if (!CanAutoFocusComposer() || args.OriginalSource is not DependencyObject source)
        {
            return;
        }
        if (IsInside(source, Composer))
        {
            return;
        }
        if (_suggest is { Open: true })
        {
            if (IsInside(source, _suggest.Card))
            {
                return;
            }
            HideEmojiSuggestions();
        }
        if (ShouldKeepClickFocus(source))
        {
            return;
        }
        ScheduleComposerFocusRestore();
    }

    private void Root_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs args)
    {
        if (args.Handled
            || !CanAutoFocusComposer()
            || IsComposerFocused()
            || IsOtherTextInputFocused())
        {
            return;
        }
        char ch = args.Character;
        if (char.IsControl(ch))
        {
            return;
        }
        bool control = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        bool alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
            .HasFlag(CoreVirtualKeyStates.Down);
        // Allow AltGr (Control+Alt together on international keyboards like Turkish Q/F),
        // while ignoring bare Ctrl+key or Alt+key shortcuts.
        if (control != alt)
        {
            return;
        }
        DependencyObject? focused = Root.XamlRoot is XamlRoot xamlRoot
            ? FocusManager.GetFocusedElement(xamlRoot) as DependencyObject
            : null;
        if (IsStatefulInputControl(focused))
        {
            return;
        }
        // Don't hijack Space when the composer is empty or a button/list item holds focus.
        if (ch == ' ' && (Composer.Text.Length == 0
            || focused is ButtonBase or ToggleSwitch or NavigationViewItem or SelectorItem))
        {
            return;
        }
        Composer.Focus(FocusState.Programmatic);
        InsertIntoComposer(ch.ToString());
        args.Handled = true;
    }

    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled
            || !CanAutoFocusComposer()
            || IsComposerFocused()
            || IsOtherTextInputFocused())
        {
            return;
        }
        bool control = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        bool alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
            .HasFlag(CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        if (control && !alt && !shift && args.Key == VirtualKey.V)
        {
            args.Handled = true;
            Composer.Focus(FocusState.Programmatic);
            _ = PasteIntoComposerAsync();
        }
        else if (!control && !alt && !shift && args.Key == VirtualKey.Back && Composer.Text.Length > 0)
        {
            DependencyObject? focused = Root.XamlRoot is XamlRoot xamlRoot
                ? FocusManager.GetFocusedElement(xamlRoot) as DependencyObject
                : null;
            if (IsStatefulInputControl(focused))
            {
                return;
            }
            args.Handled = true;
            Composer.Focus(FocusState.Programmatic);
            BackspaceInComposer();
        }
    }

    private void InsertIntoComposer(string insertion)
    {
        string text = Composer.Text ?? "";
        int start = Math.Clamp(Composer.SelectionStart, 0, text.Length);
        int length = Math.Clamp(Composer.SelectionLength, 0, text.Length - start);
        Composer.Text = text[..start] + insertion + text[(start + length)..];
        Composer.SelectionStart = start + insertion.Length;
        Composer.SelectionLength = 0;
    }

    private void BackspaceInComposer()
    {
        string text = Composer.Text ?? "";
        int start = Math.Clamp(Composer.SelectionStart, 0, text.Length);
        int length = Math.Clamp(Composer.SelectionLength, 0, text.Length - start);
        if (length > 0)
        {
            Composer.Text = text[..start] + text[(start + length)..];
            Composer.SelectionStart = start;
            Composer.SelectionLength = 0;
        }
        else if (start > 0)
        {
            int cut = start >= 2 && char.IsLowSurrogate(text[start - 1]) && char.IsHighSurrogate(text[start - 2]) ? 2 : 1;
            Composer.Text = text[..(start - cut)] + text[start..];
            Composer.SelectionStart = start - cut;
            Composer.SelectionLength = 0;
        }
    }

    private async Task PasteIntoComposerAsync()
    {
        try
        {
            DataPackageView clipboard = Clipboard.GetContent();
            if (clipboard.Contains(StandardDataFormats.StorageItems) || clipboard.Contains(StandardDataFormats.Bitmap))
            {
                await TakeAsync(clipboard);
            }
            else if (clipboard.Contains(StandardDataFormats.Text))
            {
                string pasted = await clipboard.GetTextAsync();
                if (!string.IsNullOrEmpty(pasted) && _open is not null)
                {
                    InsertIntoComposer(pasted);
                }
            }
        }
        catch (Exception)
        {
            // Clipboard may be momentarily locked by another app.
        }
    }
}
