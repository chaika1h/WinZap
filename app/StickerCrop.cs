using Windows.Foundation;

namespace WinZap;

/// <summary>The outline a sticker is cut in.</summary>
internal enum StickerShape
{
    /// <summary>None of it is cut: all of the picture, in the middle of the sticker.</summary>
    Whole,
    Square,
    /// <summary>A square with round corners.</summary>
    Soft,
    Round,
}

/// <summary>
/// What of a picture goes into a sticker: the shape, how much larger than
/// just filling it, and which point of the picture is in its middle, as
/// parts of its width and height. So the same for the preview, a photo at
/// its full size and a video's frames, whatever they are decoded at.
/// </summary>
internal readonly record struct StickerCrop(StickerShape Shape, double Zoom, double X, double Y)
{
    public const double MaxZoom = 3;

    /// <summary>What a button or a key adds to the zoom.</summary>
    public const double ZoomStep = 0.2;

    /// <summary>The corners' radius, as a part of the sticker's side.</summary>
    public static double Corner(StickerShape shape) => shape switch
    {
        StickerShape.Soft => 44.0 / 260,
        StickerShape.Round => 0.5,
        _ => 0,
    };

    /// <summary>The part of a picture of this size that is taken.</summary>
    public Rect From(double width, double height)
    {
        if (Shape == StickerShape.Whole)
        {
            return new Rect(0, 0, width, height);
        }
        double side = Math.Min(width, height) / Math.Clamp(Zoom, 1, MaxZoom);
        return new Rect(
            Math.Clamp((X * width) - (side / 2), 0, width - side),
            Math.Clamp((Y * height) - (side / 2), 0, height - side),
            side,
            side);
    }

    /// <summary>Where on a sticker of this side it goes.</summary>
    public Rect To(double width, double height, double side)
    {
        if (Shape != StickerShape.Whole)
        {
            return new Rect(0, 0, side, side);
        }
        double scale = Math.Min(side / width, side / height);
        return new Rect((side - (width * scale)) / 2, (side - (height * scale)) / 2, width * scale, height * scale);
    }
}
