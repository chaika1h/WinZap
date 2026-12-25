using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Windows.UI;

namespace WinZap;

internal static partial class Taskbar
{
    /// <summary>The picture a notification shows for a chat with none of its
    /// own, as a file: the same as in the window (Faces.cs) and in the Jump
    /// List. Its text then lines up with the notifications that have a
    /// picture. Empty when it can't be made.</summary>
    /// <param name="dark">For Windows' own dark mode, which notifications follow.</param>
    public static string PlaceholderPicture(string id, string title, bool group, bool dark)
    {
        try
        {
            (Color Top, Color Low, Color Ink) colours = Faces.Colours(id, dark);
            string initials = group ? "" : ExtractInitials(title);
            string hash = FaceHash("png", initials, group, colours);
            string dir = Path.Combine(App.DataDir, "notify-avatars");
            string target = Path.Combine(dir, $"{hash}.png");
            if (File.Exists(target))
            {
                return target;
            }
            Directory.CreateDirectory(dir);
            // Crisp at 200% scale, where the picture is 96 pixels across.
            const int Side = 96;
            byte[] bgra = DrawFace(initials, group, Side, colours);
            string temp = $"{target}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(temp, Png(bgra, Side));
                File.Move(temp, target, overwrite: true);
            }
            catch
            {
                try { File.Delete(temp); } catch { }
                throw;
            }
            return target;
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>Straight-alpha BGRA pixels as a PNG, made right away (no
    /// WinRT encoder to wait for), so a notification can show it at once.</summary>
    private static byte[] Png(byte[] bgra, int side)
    {
        int stride = side * 4 + 1;
        var raw = new byte[side * stride];
        for (int y = 0; y < side; y++)
        {
            // Each row starts with its filter: none.
            int row = y * stride;
            for (int x = 0; x < side; x++)
            {
                int from = (y * side + x) * 4;
                int to = row + 1 + x * 4;
                raw[to] = bgra[from + 2];
                raw[to + 1] = bgra[from + 1];
                raw[to + 2] = bgra[from];
                raw[to + 3] = bgra[from + 3];
            }
        }
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw);
        }
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, side);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), side);
        header[8] = 8; // bits a channel
        header[9] = 6; // red, green, blue and alpha
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        PngChunk(png, "IHDR", header);
        PngChunk(png, "IDAT", packed.ToArray());
        PngChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void PngChunk(Stream png, string type, byte[] data)
    {
        var four = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(four, data.Length);
        png.Write(four);
        byte[] name = Encoding.ASCII.GetBytes(type);
        png.Write(name);
        png.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(four, Crc32(Crc32(0xFFFFFFFF, name), data) ^ 0xFFFFFFFF);
        png.Write(four);
    }

    private static uint Crc32(uint crc, byte[] data)
    {
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }
        return crc;
    }
}
