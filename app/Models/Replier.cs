namespace WinZap;

/// <summary>Someone who wrote in a message's thread: their face is beside
/// the number of answers. Ours has no id.</summary>
internal sealed record Replier(string Id, string Name, bool Mine);
