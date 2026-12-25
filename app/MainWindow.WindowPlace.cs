using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace WinZap;

/// <summary>
/// The window opens where it was left: the same size and place, and
/// maximized if it was, as WhatsApp's does. It can't be made smaller than
/// the chat list with a chat beside it, and a size saved smaller than that
/// (or none) gives the default size, in the middle of the screen.
/// </summary>
public sealed partial class MainWindow
{
    private DispatcherTimer? _placeSave;
    private bool _placeRestored;

    /// <summary>The smallest window, in layout points (pixels at 100%).</summary>
    private const int MinWidthPoints = 720;
    private const int MinHeightPoints = 540;

    /// <summary>The size a first start (or an unusable saved size) gets.</summary>
    private const int DefaultWidthPoints = 1180;
    private const int DefaultHeightPoints = 760;

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr window);

    private OverlappedPresenter? _presenter;

    /// <summary>The window's presenter (its size, maximize and minimize).
    /// Under Native AOT the presenter Windows hands back didn't come as an
    /// OverlappedPresenter, so every use of it ("is OverlappedPresenter")
    /// quietly failed: no minimum size, the window's place never saved.
    /// WinZap makes its own and keeps it; no cast is needed.</summary>
    private OverlappedPresenter? Overlapped => _presenter;

    /// <summary>At the very start, before the title bar is set up.</summary>
    private void UsePresenter()
    {
        try
        {
            OverlappedPresenter presenter = OverlappedPresenter.Create();
            AppWindow.SetPresenter(presenter);
            _presenter = presenter;
        }
        catch (Exception)
        {
            try
            {
                _presenter = WinRT.CastExtensions.As<OverlappedPresenter>(AppWindow.Presenter);
            }
            catch (Exception)
            {
                _presenter = null;
            }
        }
    }

    /// <summary>Screen pixels per layout point for the window: its screen's
    /// display scaling times WinZap's own zoom.</summary>
    private double WindowScale()
    {
        uint dpi = 0;
        try
        {
            dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        }
        catch (Exception)
        {
            // An older Windows: 100%.
        }
        return (dpi > 0 ? dpi / 96.0 : 1) * Math.Clamp(_settings.Scale, 0.75, 2.0);
    }

    /// <summary>At start, in place of the default size.</summary>
    private void RestoreWindowPlace()
    {
        double scale = WindowScale();
        var place = new RectInt32(_settings.WindowX, _settings.WindowY, _settings.WindowWidth, _settings.WindowHeight);
        // Only a usable size, still on a screen (a monitor may have gone since).
        if (place.Width >= (int)(MinWidthPoints * scale) && place.Height >= (int)(MinHeightPoints * scale)
            && DisplayArea.GetFromRect(place, DisplayAreaFallback.None) is DisplayArea screen
            && Overlaps(place, screen.WorkArea))
        {
            AppWindow.MoveAndResize(place);
        }
        else
        {
            // The default size, within the screen's work area, centred on it.
            RectInt32 work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int width = Math.Min((int)(DefaultWidthPoints * scale), work.Width);
            int height = Math.Min((int)(DefaultHeightPoints * scale), work.Height);
            AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
        }
        ApplyMinimumSize();
        AppWindow.Changed += WindowChanged;
        // Maximized once the window is up: before, it isn't shown yet.
        Activated += (_, _) =>
        {
            if (_placeRestored)
            {
                return;
            }
            _placeRestored = true;
            if (_settings.WindowMaximized && Overlapped is OverlappedPresenter presenter)
            {
                presenter.Maximize();
            }
        };
    }

    /// <summary>The smallest size Windows lets the window be dragged to, in
    /// the pixels of the screen it is on and WinZap's zoom (set again when
    /// either changes).</summary>
    private void ApplyMinimumSize()
    {
        if (Overlapped is not OverlappedPresenter presenter)
        {
            return;
        }
        try
        {
            double scale = WindowScale();
            int width = (int)Math.Round(MinWidthPoints * scale);
            int height = (int)Math.Round(MinHeightPoints * scale);
            if (presenter.PreferredMinimumWidth != width)
            {
                presenter.PreferredMinimumWidth = width;
            }
            if (presenter.PreferredMinimumHeight != height)
            {
                presenter.PreferredMinimumHeight = height;
            }
        }
        catch (Exception)
        {
            // An older Windows App SDK: no minimum.
        }
    }

    private static bool Overlaps(RectInt32 a, RectInt32 b) =>
        a.X < b.X + b.Width - 100 && b.X < a.X + a.Width - 100 && a.Y >= b.Y - 20 && a.Y < b.Y + b.Height - 60;

    /// <summary>The window's place as it is now, into the settings: its
    /// size and place, or (maximized) only that it is maximized, the size to
    /// come back to staying the one from before. False when minimized or
    /// hidden: nothing to take.</summary>
    private bool CaptureWindowPlace()
    {
        if (!AppWindow.IsVisible)
        {
            return false;
        }
        switch (Overlapped?.State)
        {
            case OverlappedPresenterState.Minimized:
                return false;
            case OverlappedPresenterState.Maximized:
                _settings.WindowMaximized = true;
                return true;
            default:
                _settings.WindowMaximized = false;
                _settings.WindowX = AppWindow.Position.X;
                _settings.WindowY = AppWindow.Position.Y;
                _settings.WindowWidth = AppWindow.Size.Width;
                _settings.WindowHeight = AppWindow.Size.Height;
                return true;
        }
    }

    private void WindowChanged(AppWindow window, AppWindowChangedEventArgs args)
    {
        if (!(args.DidSizeChange || args.DidPositionChange || args.DidPresenterChange))
        {
            return;
        }
        // Moved to a screen with other display scaling: the minimum follows.
        ApplyMinimumSize();
        if (!CaptureWindowPlace())
        {
            return;
        }
        // Saved once the dragging stops.
        if (_placeSave is null)
        {
            _placeSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _placeSave.Tick += (_, _) =>
            {
                _placeSave.Stop();
                _settings.Save();
            };
        }
        _placeSave.Stop();
        _placeSave.Start();
    }

    /// <summary>On quitting or going to the tray, while the window is still
    /// shown: its place as it is, saved now (not only what the window's
    /// change events had noted).</summary>
    private void SaveWindowPlace()
    {
        _placeSave?.Stop();
        if (CaptureWindowPlace() || _settings.WindowWidth > 0)
        {
            _settings.Save();
        }
    }
}
