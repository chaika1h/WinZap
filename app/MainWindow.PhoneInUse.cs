using System.Text.Json;

namespace WinZap;

/// <summary>
/// Notifications that know when the phone is in use. WhatsApp doesn't tell a
/// linked device that the phone app is open, but it does tell it when the
/// phone reads a chat or sends a message (the engine's "elsewhere" event).
/// That chat's notification here is cleared at once. With "Quiet while I'm
/// using my phone" on, a notification also waits a moment and doesn't come
/// if the phone reads its chat meanwhile (the chat was open there); and for a
/// minute after the phone was last used, notifications come silently: into
/// the notification centre, without a banner or sound.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How long a notification waits for the phone to read its chat.</summary>
    private static readonly TimeSpan PhoneHold = TimeSpan.FromSeconds(2);

    /// <summary>How long the phone counts as in use after it read or sent.</summary>
    private static readonly TimeSpan PhoneInUseFor = TimeSpan.FromMinutes(1);

    /// <summary>Older than this, a read or send from the phone is news caught
    /// up on, not a sign it is in use now (allows for the clocks differing).</summary>
    private static readonly TimeSpan PhoneUseFresh = TimeSpan.FromMinutes(5);

    /// <summary>Until when the phone counts as in use.</summary>
    private DateTime _phoneInUseUntil = DateTime.MinValue;

    /// <summary>Per chat, how many times the phone read it: a waiting
    /// notification comes only if this didn't change while it waited.</summary>
    private readonly Dictionary<string, int> _readElsewhere = new();

    private bool PhoneInUse => _settings.QuietWhilePhoneInUse && DateTime.UtcNow < _phoneInUseUntil;

    /// <summary>The phone (or another linked device) read a chat or sent a
    /// message in it.</summary>
    private void OnElsewhere(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        if (chat.Length > 0)
        {
            _readElsewhere[chat] = _readElsewhere.GetValueOrDefault(chat) + 1;
            Notifier.Remove(chat);
        }
        long at = json.TryGetProperty("at", out JsonElement when) ? when.GetInt64() : 0;
        if (at > 0)
        {
            DateTime now = DateTime.UtcNow;
            if (now - DateTimeOffset.FromUnixTimeSeconds(at).UtcDateTime < PhoneUseFresh)
            {
                _phoneInUseUntil = now + PhoneInUseFor;
            }
        }
    }

    /// <summary>Shown after a moment, unless the phone read its chat meanwhile.</summary>
    private async Task HoldNotificationAsync(JsonElement json, string chat)
    {
        int reads = _readElsewhere.GetValueOrDefault(chat);
        await Task.Delay(PhoneHold);
        if (_quitting)
        {
            return;
        }
        if (_readElsewhere.GetValueOrDefault(chat) != reads)
        {
            Notifier.Note("not shown: read on the phone");
            return;
        }
        OnNotify(json, held: true);
    }
}
