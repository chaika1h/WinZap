namespace WinZap;

/// <summary>Pictures from files, decoded small.</summary>
/// <summary>One person's reaction to a message.</summary>
public sealed partial class Reaction
{
    public string Emoji { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Who gave it, for their picture; empty for ours.</summary>
    public string Sender { get; set; } = "";
    public bool Mine { get; set; }
}
