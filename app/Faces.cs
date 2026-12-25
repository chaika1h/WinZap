using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace WinZap;

/// <summary>
/// Who has no picture of their own: a person, a group or a community on one
/// of ten colours picked by their id, the same one everywhere (the chat
/// list, the header, the info, a call, a notification) and the same as their
/// name's in a group. The ten are as light and as strong as each other, a
/// pale ground under a deep ink on light and a deep one under a bright ink
/// on dark, so none stands out and all read the same.
///
/// A person's or a group's is drawn by PersonPicture's template (App.xaml)
/// in the ground and the ink this gives it, from code (<see cref="Show"/>) or
/// from XAML (local:Faces.Id); a community's, a rounded square, by
/// MainWindow.TileAvatar. Outside the window (notifications, the Jump List),
/// Taskbar draws them from the same colours and shapes.
/// </summary>
public sealed partial class Faces : DependencyObject
{
    /// <summary>The ground's top and foot, and the letters or icon on it.</summary>
    private static readonly (uint Top, uint Low, uint Ink)[] Light =
    [
        (0xFEE7E3, 0xFED4CE, 0x9F2F27), // Coral
        (0xFFE8D9, 0xFCD7C0, 0x8D4602), // Orange
        (0xF8EBD5, 0xF1DDB9, 0x775600), // Amber
        (0xEAF0D8, 0xDCE5BE, 0x576401), // Olive
        (0xDFF3E2, 0xC8EACE, 0x026F31), // Green
        (0xD6F4F1, 0xB9EBE7, 0x006B66), // Turquoise
        (0xDDF0FE, 0xC3E5FE, 0x026392), // Blue
        (0xE7ECFF, 0xD6DEFE, 0x4450AF), // Indigo
        (0xF3E8FE, 0xE9D7FB, 0x743F9C), // Purple
        (0xFEE5EF, 0xFCD2E3, 0x972E65), // Pink
    ];

    private static readonly (uint Top, uint Low, uint Ink)[] Dark =
    [
        (0x5E3833, 0x4B2A26, 0xFEABA0), // Coral
        (0x5B3B27, 0x482D1A, 0xF7B386), // Orange
        (0x52411F, 0x413113, 0xE5BE77), // Amber
        (0x414825, 0x323819, 0xBECD82), // Olive
        (0x2D4C34, 0x203B26, 0x95D7A2), // Green
        (0x184D4A, 0x0C3C3A, 0x6ED9D2), // Turquoise
        (0x26485E, 0x1A374B, 0x86CDFF), // Blue
        (0x3A4161, 0x2C324E, 0xB2C0FF), // Indigo
        (0x4C3C5A, 0x3B2D48, 0xD6B3F6), // Purple
        (0x5A3747, 0x482937, 0xF7A9CB), // Pink
    ];

    private static readonly LinearGradientBrush?[] Grounds = new LinearGradientBrush?[Light.Length];
    private static readonly SolidColorBrush?[] Inks = new SolidColorBrush?[Light.Length];
    private static readonly SolidColorBrush?[] Tints = new SolidColorBrush?[Light.Length];

    // --- colours -------------------------------------------------------------

    /// <summary>Which of the ten an id gets: from what is before its "@", so
    /// that a number alone is given what its chat is. FNV-1a: the same one
    /// every run (string.GetHashCode isn't).</summary>
    private static int Index(string id)
    {
        uint hash = 2166136261;
        foreach (char letter in id)
        {
            if (letter == '@')
            {
                break;
            }
            hash = (hash ^ letter) * 16777619;
        }
        // Its last bits alone tell similar numbers apart badly.
        hash ^= hash >> 15;
        return (int)(hash % (uint)Light.Length);
    }

    private static Color Of(uint rgb, byte alpha = 0xFF) =>
        Microsoft.UI.ColorHelper.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>The three colours themselves, for what isn't drawn by XAML
    /// (safe off the UI thread).</summary>
    public static (Color Top, Color Low, Color Ink) Colours(string id, bool dark)
    {
        (uint top, uint low, uint ink) = (dark ? Dark : Light)[Index(id)];
        return (Of(top), Of(low), Of(ink));
    }

    /// <summary>What a picture stands on. One brush per colour, which takes
    /// the theme's own when it changes, like the two below.</summary>
    public static Brush Ground(string id)
    {
        int index = Index(id);
        return Grounds[index] ??= Theme.PairedDown((Of(Light[index].Top), Of(Light[index].Low)), (Of(Dark[index].Top), Of(Dark[index].Low)));
    }

    /// <summary>The letters, the icon, and somebody's name in a group.</summary>
    public static SolidColorBrush Ink(string id)
    {
        int index = Index(id);
        return Inks[index] ??= Theme.Paired(Of(Light[index].Ink), Of(Dark[index].Ink));
    }

    /// <summary>A little of the ink, under it: a member's tag.</summary>
    public static SolidColorBrush Tint(string id)
    {
        int index = Index(id);
        return Tints[index] ??= Theme.Paired(Of(Light[index].Ink, 0x1F), Of(Dark[index].Ink, 0x33));
    }

    /// <summary>The light around the picture in the info: between the ink
    /// and the ground, as strong as a photo's.</summary>
    public static Color Glow(string id)
    {
        (_, Color low, Color ink) = Colours(id, Theme.Current != ElementTheme.Light);
        static byte Between(byte a, byte b) => (byte)((a + b) / 2);
        return Color.FromArgb(0xFF, Between(low.R, ink.R), Between(low.G, ink.G), Between(low.B, ink.B));
    }

    // --- pictures ------------------------------------------------------------

    /// <summary>Whose a PersonPicture is, for its colours (local:Faces.Id).</summary>
    public static readonly DependencyProperty IdProperty = DependencyProperty.RegisterAttached(
        "Id", typeof(string), typeof(Faces), new PropertyMetadata(null, OnIdChanged));

    public static string? GetId(DependencyObject element) => (string?)element.GetValue(IdProperty);

    public static void SetId(DependencyObject element, string? value) => element.SetValue(IdProperty, value);

    private static void OnIdChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is PersonPicture picture && args.NewValue is string id)
        {
            picture.Background = Ground(id);
            picture.Foreground = Ink(id);
        }
    }

    /// <summary>Whose it is now: their picture, or without one a group's
    /// icon, a person's initials, or a silhouette for one known only by a
    /// number.</summary>
    public static void Show(PersonPicture face, string id, string name, ImageSource? picture, bool group = false)
    {
        SetId(face, id);
        // Asked for both, PersonPicture shows the icon.
        face.IsGroup = group && picture is null;
        face.Initials = "";
        face.DisplayName = MessageItem.AvatarDisplayName(name);
        face.ProfilePicture = picture;
    }

    /// <summary>Their picture came, whatever was shown until then.</summary>
    public static void Fill(PersonPicture face, ImageSource picture)
    {
        face.IsGroup = false;
        face.ProfilePicture = picture;
    }

    /// <summary>Nothing but the ground, while a picture is still read or asked
    /// for: letters it then takes the place of would only flash.</summary>
    public static void Wait(PersonPicture face)
    {
        face.IsGroup = false;
        face.Initials = Nothing;
    }

    public static bool Waits(PersonPicture face) => face.ProfilePicture is null && face.Initials == Nothing;

    /// <summary>It waited, and there is no picture.</summary>
    public static void ShowNone(PersonPicture face, bool group)
    {
        face.Initials = "";
        face.IsGroup = group;
    }

    /// <summary>Initials that say nothing: with none, PersonPicture would
    /// make its own of the name.</summary>
    private const string Nothing = " ";

    public static PersonPicture Make(string id, string name, double size, ImageSource? picture = null, bool group = false)
    {
        var face = new PersonPicture { Width = size, Height = size };
        Show(face, id, name, picture, group);
        return face;
    }
}
