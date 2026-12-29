using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.UI;

namespace WinZap;

/// <summary>
/// The map that goes with a place we send: OpenStreetMap's squares, which the
/// engine brings, a pin where the place is, and whose map it is in the
/// corner. It is in the message itself, so it is small.
/// </summary>
internal static class MapPicture
{
    /// <summary>In the shape of a place's card, and its size at 150%.</summary>
    public const int Wide = 420, High = 225;
    private const int Largest = 30_000;

    /// <summary>One square, and where its corner goes.</summary>
    public sealed record Piece(int Left, int Top, byte[] Png);

    /// <summary>How near to look: further off for a place that is only known
    /// about.</summary>
    /// <param name="off">By how many metres it may be wrong.</param>
    public static int Zoom(double off) => off > 1000 ? 14 : off > 250 ? 15 : 16;

    public static Piece[] Read(JsonElement pieces) => pieces.EnumerateArray()
        .Select(piece => new Piece(piece.GetProperty("left").GetInt32(), piece.GetProperty("top").GetInt32(), piece.GetProperty("png").GetBytesFromBase64()))
        .ToArray();

    /// <summary>A JPEG; null when it couldn't be drawn.</summary>
    public static async Task<byte[]?> DrawAsync(Piece[] pieces)
    {
        try
        {
            CanvasDevice device = CanvasDevice.GetSharedDevice();
            using var target = new CanvasRenderTarget(device, Wide, High, 96);
            var squares = new List<CanvasBitmap>();
            try
            {
                foreach (Piece piece in pieces)
                {
                    using var stream = new InMemoryRandomAccessStream();
                    await stream.WriteAsync(piece.Png.AsBuffer());
                    stream.Seek(0);
                    squares.Add(await CanvasBitmap.LoadAsync(device, stream, 96));
                }
                using CanvasDrawingSession draw = target.CreateDrawingSession();
                draw.Clear(Microsoft.UI.Colors.White);
                for (int at = 0; at < pieces.Length; at++)
                {
                    draw.DrawImage(squares[at], pieces[at].Left, pieces[at].Top);
                }
                Pin(draw, new Vector2(Wide / 2, High / 2));
                Whose(draw);
            }
            finally
            {
                squares.ForEach(square => square.Dispose());
            }
            return await JpegAsync(target);
        }
        catch (Exception error)
        {
            // The graphics device went, or a square isn't a picture: without it.
            CrashLog.Write("drawing a map", error);
            return null;
        }
    }

    /// <summary>Its point is the place.</summary>
    private static void Pin(CanvasDrawingSession draw, Vector2 point)
    {
        const float round = 14, up = 30;
        draw.FillEllipse(point, 8, 3.5f, Color.FromArgb(0x55, 0, 0, 0));
        using var path = new CanvasPathBuilder(draw);
        path.BeginFigure(point);
        path.AddCubicBezier(point + new Vector2(-4, -9), point + new Vector2(-round, -18), point + new Vector2(-round, -up));
        path.AddArc(point + new Vector2(round, -up), round, round, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Large);
        path.AddCubicBezier(point + new Vector2(round, -18), point + new Vector2(4, -9), point);
        path.EndFigure(CanvasFigureLoop.Closed);
        using CanvasGeometry pin = CanvasGeometry.CreatePath(path);
        draw.FillGeometry(pin, Color.FromArgb(0xFF, 0xD4, 0x2F, 0x2F));
        draw.DrawGeometry(pin, Microsoft.UI.Colors.White, 2);
        draw.FillCircle(point - new Vector2(0, up), 5, Microsoft.UI.Colors.White);
    }

    /// <summary>As its license asks, where maps have it.</summary>
    private static void Whose(CanvasDrawingSession draw)
    {
        using var format = new CanvasTextFormat { FontFamily = "Segoe UI", FontSize = 13, WordWrapping = CanvasWordWrapping.NoWrap };
        using var words = new CanvasTextLayout(draw, Owner, format, Wide, High);
        Rect size = words.LayoutBounds;
        float left = (float)(Wide - size.Width - 6), top = (float)(High - size.Height - 2);
        draw.FillRectangle(left - 6, top - 2, Wide - left + 6, High - top + 2, Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
        draw.DrawTextLayout(words, left, top, Color.FromArgb(0xFF, 0x33, 0x33, 0x33));
    }

    public const string Owner = "© OpenStreetMap";

    /// <summary>As good as it can be and still be small enough: streets close
    /// together take more.</summary>
    private static async Task<byte[]?> JpegAsync(CanvasRenderTarget target)
    {
        for (float quality = 0.85f; quality > 0.3f; quality -= 0.1f)
        {
            using var stream = new InMemoryRandomAccessStream();
            await target.SaveAsync(stream, CanvasBitmapFileFormat.Jpeg, quality);
            if (stream.Size <= Largest)
            {
                var jpeg = new byte[stream.Size];
                stream.Seek(0);
                await stream.ReadAsync(jpeg.AsBuffer(), (uint)jpeg.Length, InputStreamOptions.None);
                return jpeg;
            }
        }
        return null;
    }
}
