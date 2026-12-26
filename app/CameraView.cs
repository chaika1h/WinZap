using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Core;

namespace WinZap;

/// <summary>
/// The camera's picture, live and the way a mirror shows us: to take a photo
/// by, or to see that it works. (A call has its own, <see cref="CallCamera"/>,
/// whose frames go to the engine.)
/// </summary>
internal sealed class CameraView : IDisposable
{
    public MediaCapture Capture { get; } = new();

    public MediaPlayerElement Picture { get; } = new()
    {
        AutoPlay = true,
        Stretch = Stretch.UniformToFill,
        RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
        RenderTransform = new ScaleTransform { ScaleX = -1 },
    };

    private CameraView()
    {
    }

    /// <param name="device">Windows' id for it; empty for its default.</param>
    public static async Task<CameraView> OpenAsync(string device)
    {
        var camera = new CameraView();
        try
        {
            var setup = new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            };
            if (device.Length > 0)
            {
                setup.VideoDeviceId = device;
            }
            await camera.Capture.InitializeAsync(setup);
            MediaFrameSource source = camera.Capture.FrameSources.Values
                .Where(candidate => candidate.Info.SourceKind == MediaFrameSourceKind.Color)
                .OrderBy(candidate => candidate.Info.MediaStreamType == MediaStreamType.VideoPreview ? 0 : 1)
                .FirstOrDefault() ?? throw new InvalidOperationException(Strings.T("No camera was found."));
            camera.Picture.Source = MediaSource.CreateFromMediaFrameSource(source);
            return camera;
        }
        catch (Exception)
        {
            camera.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Picture.Source is MediaSource media)
        {
            Picture.Source = null;
            media.Dispose();
        }
        Capture.Dispose();
    }
}
