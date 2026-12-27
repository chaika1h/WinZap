using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

namespace WinZap;

/// <summary>The send screen's photos: drawing on them, hiding a place,
/// cropping, turning, HD and once.</summary>
public sealed partial class MainWindow
{
    private sealed partial class SendScreen
    {
        /// <summary>The pen's colours; the highlighter's are the same, let through.</summary>
        private static readonly (string Name, Windows.UI.Color Colour)[] Inks =
        [
            ("Red", Windows.UI.Color.FromArgb(0xFF, 0xE5, 0x39, 0x2F)),
            ("Orange", Windows.UI.Color.FromArgb(0xFF, 0xF5, 0x9A, 0x23)),
            ("Yellow", Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xD9, 0x3B)),
            ("Green", Windows.UI.Color.FromArgb(0xFF, 0x2F, 0xA8, 0x4F)),
            ("Blue", Windows.UI.Color.FromArgb(0xFF, 0x2F, 0x7D, 0xE1)),
            ("White", Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
            ("Black", Windows.UI.Color.FromArgb(0xFF, 0x1C, 0x1A, 0x19)),
        ];

        /// <summary>How thick, as a part of the photo's longer side, and how
        /// large the dot that stands for it is.</summary>
        private static readonly (string Name, double Thick, double Dot)[] Sizes =
            [("Thin", 0.006, 4), ("Medium", 0.011, 8), ("Thick", 0.021, 13)];

        private const double HighlighterThicker = 3.3;
        private const byte HighlighterThrough = 0x78;

        private static readonly (string Name, double Shape)[] Shapes =
            [("Free", 0), ("Square", 1), ("4:3", 4.0 / 3), ("3:4", 3.0 / 4), ("16:9", 16.0 / 9)];

        private readonly SendFrame _photo = new();
        private PhotoStage _stage = null!;
        private int _photoTools, _drawTools, _cropTools, _hideTools;
        private SendTool _hd = null!, _once = null!, _pen = null!, _highlighter = null!;
        private SendTool _undoLine = null!, _undoPlace = null!, _wholeAgain = null!;
        private readonly List<SendTool> _sizeTools = new(), _shapeTools = new();
        private readonly List<Border> _inkRings = new();
        private int _penInk, _highlighterInk = 2, _size = 1;

        private void BuildPhoto()
        {
            _stage = new PhotoStage(_photo);
            _stage.Edited += edits =>
            {
                if (Item is { Kind: "image" } item)
                {
                    item.Edits = edits;
                    Sync();
                }
            };
            _stage.Touched += () => _roomHost.Focus(FocusState.Pointer);

            _hd = new SendTool(FluentIcons.Hd, "HD", Strings.T("Send in HD quality"), () => Change(item => item.Hd = !item.Hd));
            _once = OnceTool();
            _photoTools = _bar.Add(new object?[]
            {
                new SendTool(FluentIcons.Crop, Strings.T("Crop"), Strings.T("Crop"), () => Use(PhotoTool.Crop)),
                new SendTool(FluentIcons.Pen, Strings.T("Draw"), Strings.T("Draw"), () => Use(PhotoTool.Draw)),
                new SendTool(FluentIcons.Blur, Strings.T("Hide"), Strings.T("Blur part of the photo"), () => Use(PhotoTool.Hide)),
                RotateTool(),
                null,
                _hd,
                _once,
            });

            _pen = new SendTool(FluentIcons.Pen, Strings.T("Pen"), Strings.T("Pen"), () => Use(PhotoTool.Draw));
            _highlighter = new SendTool(FluentIcons.Highlighter, Strings.T("Highlight"), Strings.T("Highlight"), () => Use(PhotoTool.Highlight));
            _undoLine = new SendTool(FluentIcons.Undo, "", Strings.T("Undo"), () => Undo());
            var draw = new List<object?> { _pen, _highlighter, null };
            for (int ink = 0; ink < Inks.Length; ink++)
            {
                draw.Add(InkButton(ink));
            }
            draw.Add(null);
            for (int size = 0; size < Sizes.Length; size++)
            {
                int which = size;
                var tool = new SendTool("", "", Strings.T(Sizes[size].Name), () =>
                {
                    _size = which;
                    TakePen();
                });
                tool.Wear(new Ellipse { Width = Sizes[size].Dot, Height = Sizes[size].Dot, Fill = Theme.Brush("TextFillColorPrimaryBrush") });
                _sizeTools.Add(tool);
                draw.Add(tool);
            }
            draw.AddRange(new object?[] { null, _undoLine, DoneButton() });
            _drawTools = _bar.Add(draw);

            var crop = new List<object?>();
            foreach ((string name, double shape) in Shapes)
            {
                string words = shape is 0 or 1 ? Strings.T(name) : name;
                var tool = new SendTool("", words, words, () => _stage.CropTo(shape));
                _shapeTools.Add(tool);
                crop.Add(tool);
            }
            _wholeAgain = new SendTool(FluentIcons.Reset, "", Strings.T("Reset"), () => Undo());
            crop.AddRange(new object?[] { null, RotateTool(), _wholeAgain, DoneButton() });
            _cropTools = _bar.Add(crop);

            TextBlock hint = InfoPieces.Words(Strings.T("Drag over what you want to hide"), 13, second: true);
            hint.Margin = new Thickness(12, 0, 8, 0);
            _undoPlace = new SendTool(FluentIcons.Undo, "", Strings.T("Undo"), () => Undo());
            _hideTools = _bar.Add(new object?[] { hint, _undoPlace, DoneButton() });
        }

        private SendTool OnceTool() => new(FluentIcons.Once, Strings.T("Once"), Strings.T("Recipient can only open this once"), () =>
        {
            if (Item is MediaDraft item)
            {
                item.ViewOnce = !item.ViewOnce;
                Sync();
            }
        });

        private SendTool RotateTool() => new(FluentIcons.Rotate, "", Strings.T("Rotate 90°"), Rotate);

        private Button DoneButton()
        {
            var done = new Button
            {
                Content = Strings.T("Done"),
                Style = Res<Style>("AccentButtonStyle"),
                Height = 32,
                MinHeight = 0,
                Margin = new Thickness(6, 0, 2, 0),
                Padding = new Thickness(15, 0, 15, 0),
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center,
                AllowFocusOnInteraction = false,
            };
            done.Click += (_, _) => Use(PhotoTool.None);
            return done;
        }

        private Button InkButton(int ink)
        {
            var ring = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(2),
                BorderBrush = Theme.Brush("AccentFillColorDefaultBrush"),
                Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(Motion.Faster) },
            };
            _inkRings.Add(ring);
            Button button = InfoPieces.Quiet(
                new Grid
                {
                    Children =
                    {
                        ring,
                        new Ellipse
                        {
                            Width = 18,
                            Height = 18,
                            Fill = new SolidColorBrush(Inks[ink].Colour),
                            Stroke = Theme.Brush("ControlStrokeColorDefaultBrush"),
                            StrokeThickness = 1,
                        },
                    },
                },
                36, Strings.T(Inks[ink].Name), () =>
                {
                    if (_stage.Tool == PhotoTool.Highlight)
                    {
                        _highlighterInk = ink;
                    }
                    else
                    {
                        _penInk = ink;
                    }
                    TakePen();
                });
            button.Width = 28;
            return button;
        }

        // --- a photo on the page --------------------------------------------------------

        private FrameworkElement ShowPhoto(MediaDraft item)
        {
            if (item.Kind == "image")
            {
                _stage.Show(item.Whole, item.WholeWidth, item.WholeHeight, item.Rotation, item.Edits, () => ReadPhotoAsync(item.WholePath));
            }
            else
            {
                // A moving GIF, sent as the file it is: only looked at.
                _stage.Show(item.Preview, item.Width, item.Height, 0, PhotoEdits.None, () => Task.FromResult<(byte[], int, int)?>(null));
            }
            return _photo.View;
        }

        private int PhotoTools(MediaDraft item)
        {
            PhotoTool tool = _stage.Tool;
            _hd.Set(item.Hd);
            _once.Set(item.ViewOnce);
            _pen.Set(tool == PhotoTool.Draw);
            _highlighter.Set(tool == PhotoTool.Highlight);
            _undoLine.Allow(item.Edits.Strokes.Count > 0);
            _undoPlace.Allow(item.Edits.Blurs.Count > 0);
            _wholeAgain.Allow(item.Edits.Cropped || item.Edits.Shape > 0);
            for (int at = 0; at < Shapes.Length; at++)
            {
                _shapeTools[at].Set(Math.Abs(Shapes[at].Shape - item.Edits.Shape) < 0.001);
            }
            return tool switch
            {
                PhotoTool.Draw or PhotoTool.Highlight => _drawTools,
                PhotoTool.Crop => _cropTools,
                PhotoTool.Hide => _hideTools,
                _ => _photoTools,
            };
        }

        private void TakePen()
        {
            bool through = _stage.Tool == PhotoTool.Highlight;
            int ink = through ? _highlighterInk : _penInk;
            Windows.UI.Color colour = Inks[ink].Colour;
            _stage.Ink = through ? Windows.UI.Color.FromArgb(HighlighterThrough, colour.R, colour.G, colour.B) : colour;
            _stage.Thick = Sizes[_size].Thick * (through ? HighlighterThicker : 1);
            for (int at = 0; at < _inkRings.Count; at++)
            {
                _inkRings[at].Opacity = at == ink ? 1 : 0;
            }
            for (int at = 0; at < _sizeTools.Count; at++)
            {
                _sizeTools[at].Set(at == _size);
            }
        }

        // --- its tools ---------------------------------------------------------------------

        /// <summary>A tool taken up, or (None) put down: what was done with
        /// it stays, and is made into the file that is sent while nobody
        /// waits for it.</summary>
        private void Use(PhotoTool tool, bool focus = true)
        {
            if (_stage.Tool == tool || (tool != PhotoTool.None && (_sending || Item is not { Kind: "image" })))
            {
                return;
            }
            _photo.Settle();
            _stage.Tool = tool;
            TakePen();
            Sync();
            if (tool == PhotoTool.None && Item is { Kind: "image" } item)
            {
                _ = MakeAsync(item);
            }
            if (focus)
            {
                (tool == PhotoTool.None ? (Control)_caption : _roomHost).Focus(FocusState.Programmatic);
            }
        }

        /// <summary>The last thing the tool in use did is undone; the crop,
        /// which is one thing however often it is moved, all of it.</summary>
        private bool Undo()
        {
            if (Item is not { Kind: "image" } item)
            {
                return false;
            }
            PhotoEdits before = item.Edits;
            item.Edits = _stage.Tool switch
            {
                PhotoTool.Draw or PhotoTool.Highlight when before.Strokes.Count > 0 => before.WithoutLastStroke(),
                PhotoTool.Hide when before.Blurs.Count > 0 => before.WithoutLastBlur(),
                PhotoTool.Crop => before with { Crop = MarkupRect.Whole, Shape = 0 },
                _ => before,
            };
            if (item.Edits == before)
            {
                return false;
            }
            ShowPhoto(item);
            Sync();
            return true;
        }

        private void Change(Action<MediaDraft> change)
        {
            if (Item is { Kind: "image" } item)
            {
                change(item);
                Sync();
                _ = MakeAsync(item);
            }
        }

        private void Rotate()
        {
            if (_sending || Item is not MediaDraft item)
            {
                return;
            }
            SendFrame frame = item.Kind == "video" ? _film : _photo;
            frame.Settle();
            item.Rotation = (item.Rotation + 90) % 360;
            item.Edits = item.Edits.Turned();
            frame.Turn(() =>
            {
                if (!ReferenceEquals(Item, item) || _closed)
                {
                    return;
                }
                if (item.Kind == "video")
                {
                    ShowVideo(item);
                }
                else
                {
                    ShowPhoto(item);
                }
                Sync();
            });
            if (item.Kind == "image" && _stage.Tool == PhotoTool.None)
            {
                _ = MakeAsync(item);
            }
        }

        // --- the file that is sent -------------------------------------------------------------

        /// <summary>A photo's file as it is to be sent, made again after a
        /// change, and once more if it changed meanwhile. False when it
        /// can't be made.</summary>
        private Task<bool> MakeAsync(MediaDraft item) =>
            item.Making is { IsCompleted: false } going ? going : item.Making = MakeNowAsync(item);

        private async Task<bool> MakeNowAsync(MediaDraft item)
        {
            while (!item.PhotoReady)
            {
                (bool Hd, int Rotation, PhotoEdits Edits) wanted = item.Wanted;
                PreparedPhoto? made = null;
                try
                {
                    made = item.SourceFile is null ? null : await PreparePhotoAsync(item.SourceFile, wanted.Hd, wanted.Rotation, wanted.Edits);
                }
                catch (Exception error)
                {
                    CrashLog.Write("making a photo to send", error);
                }
                if (_closed || item.Removed)
                {
                    // Left meanwhile, its files gone: this one goes too.
                    if (made is not null)
                    {
                        TryDelete(made.Path);
                    }
                    return false;
                }
                if (made is null)
                {
                    _window.Toast(Strings.T("Couldn't apply the photo edits."), ToastKind.Error);
                    return false;
                }
                // Decoded before it is shown, or its small picture would blink.
                ImageSource? preview = await Pictures.LoadReadyAsync(made.Path, 400);
                if (_closed || item.Removed)
                {
                    TryDelete(made.Path);
                    return false;
                }
                if (item.Path != item.WholePath)
                {
                    TryDelete(item.Path);
                }
                item.Path = made.Path;
                item.Width = made.Width;
                item.Height = made.Height;
                item.Thumb = made.Thumb;
                item.FileSize = new FileInfo(made.Path).Length;
                item.Preview = preview ?? new BitmapImage(new Uri(made.Path)) { DecodePixelWidth = 400 };
                item.Made = wanted;
                if (ReferenceEquals(Item, item))
                {
                    ShowGlow(item);
                }
                Sync();
            }
            return true;
        }
    }
}
