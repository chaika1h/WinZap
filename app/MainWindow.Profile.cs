using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;

namespace WinZap;

/// <summary>
/// Settings' first page, ours: the picture (with a camera on it, and a menu),
/// what others see of us, each with its own way to change or copy it, and the
/// account itself.
/// </summary>
public sealed partial class MainWindow
{
    private const string AccountInfoHelp = "https://faq.whatsapp.com/227626810186044";
    private const string DeleteAccountHelp = "https://faq.whatsapp.com/2138577903196467";

    /// <summary>The page's picture, while it is open.</summary>
    private PersonPicture? _profilePicture;
    private string _mePhone = "";
    private string _meUsername = "";

    private void BuildMePage(SettingsPage page)
    {
        page.Body.Children.Add(MyFace(page));
        SettingRow phone = CopyRow("phone", () => _mePhone, () => _mePhone.Replace(" ", ""));
        page.Card("seen",
            NameRow(page),
            AboutRow(page),
            CopyRow("username", () => _meUsername.Length > 0 ? "@" + _meUsername : Strings.T("None"), () => _meUsername.Length > 0 ? "@" + _meUsername : "").View,
            phone.View);
        void Site(string link) => _ = Windows.System.Launcher.LaunchUriAsync(new Uri(link));
        page.Card("account",
            page.Go("report", () => Site(AccountInfoHelp), outside: true),
            page.Go("delete", () => Site(DeleteAccountHelp), outside: true),
            page.Act("logout", SettingsPage.Word(Strings.T("Log out"), () => Logout_Click(this, new RoutedEventArgs()), danger: true)));
        page.WhenLeft(() => _profilePicture = null);

        // What isn't changed here, and a button that copies it.
        SettingRow CopyRow(string id, Func<string> shown, Func<string> copied)
        {
            TextBlock value = InfoPieces.Words("", 13.5, second: true);
            value.IsTextSelectionEnabled = true;
            Button copy = InfoPieces.Tool(FluentIcons.Copy, Strings.T("Copy"), () => CopyText(copied()), width: 32, height: 32, size: 17);
            page.Follow(() =>
            {
                value.Text = shown();
                copy.Visibility = copied().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            });
            return page.Row(id, SettingsPage.Side(8, value, copy));
        }
    }

    /// <summary>Our picture, name and number; a click on the picture says what
    /// can be done with it.</summary>
    private StackPanel MyFace(SettingsPage page)
    {
        const double size = 104;
        _profilePicture = new PersonPicture
        {
            Width = size,
            Height = size,
            ProfilePicture = _meAvatar.ProfilePicture,
            DisplayName = _meName.Text,
            Tag = _meAvatar.Tag,
        };
        Faces.SetId(_profilePicture, _me);
        var badge = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = Res<Brush>("SolidBackgroundFillColorTertiaryBrush"),
            BorderBrush = Res<Brush>("CardStrokeColorDefaultSolidBrush"),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = FluentIcons.Make(FluentIcons.Camera, 17),
        };
        Button face = null!;
        face = InfoPieces.Quiet(_profilePicture, size, Strings.T("Profile photo"), () =>
            PictureMenu().ShowAt(face, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
            {
                Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom,
            }));
        face.Width = size;
        face.CornerRadius = new CornerRadius(size / 2);
        // Beside the button, not in it: that is cut round, and the badge with it.
        var both = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, Children = { face, badge } };
        WantHiRes(_me, _profilePicture);
        TextBlock name = InfoPieces.Words("", 22, strong: true), number = InfoPieces.Words("", 13.5, second: true);
        name.HorizontalAlignment = number.HorizontalAlignment = HorizontalAlignment.Center;
        name.Margin = new Thickness(0, 10, 0, 0);
        page.Follow(() =>
        {
            name.Text = _meName.Text;
            number.Text = _mePhone;
            if (_profilePicture is not null)
            {
                _profilePicture.DisplayName = _meName.Text;
            }
        });
        return new StackPanel { Margin = new Thickness(0, 4, 0, 8), Children = { both, name, number } };
    }

    /// <summary>Our name: the pencil turns it into a box, saved with Enter or
    /// the tick, left as it was with Esc.</summary>
    private FrameworkElement NameRow(SettingsPage page)
    {
        TextBlock value = InfoPieces.Words("", 13.5, second: true);
        value.MaxWidth = 300;
        var box = new TextBox { Width = 230, MaxLength = 25, PlaceholderText = Strings.T("Your name"), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, Strings.T("Your name"));
        Button edit = null!, save = null!;
        void Turn(bool on)
        {
            value.Visibility = edit.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            box.Visibility = save.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on)
            {
                box.Text = _meName.Text;
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            }
        }
        void Save()
        {
            string name = box.Text.Trim();
            if (name.Length > 0 && name != _meName.Text)
            {
                _meName.Text = name;
                _meAvatar.DisplayName = name;
                Engine.SetName(name);
                page.Ask();
            }
            Turn(false);
        }
        edit = InfoPieces.Tool(FluentIcons.Edit, Strings.T("Edit"), () => Turn(true), width: 32, height: 32, size: 17);
        save = InfoPieces.Quiet(FluentIcons.MakeSmall(FluentIcons.Small.Tick, 16), 32, Strings.T("Save"), Save);
        save.Width = 32;
        save.Visibility = Visibility.Collapsed;
        box.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape)
            {
                args.Handled = true;
                if (args.Key == Windows.System.VirtualKey.Enter)
                {
                    Save();
                }
                else
                {
                    Turn(false);
                }
            }
        };
        page.Follow(() => value.Text = _meName.Text);
        return page.Row("name", SettingsPage.Side(8, value, box, edit, save)).View;
    }

    /// <summary>What we say about ourselves, and until when.</summary>
    private FrameworkElement AboutRow(SettingsPage page)
    {
        TextBlock value = InfoPieces.Words("", 13.5, second: true);
        value.MaxWidth = 300;
        page.Follow(() => value.Text = _aboutText.Length == 0 && _aboutEmoji.Length == 0 ? Strings.T("None") : $"{_aboutEmoji} {_aboutText}".Trim());
        Button edit = InfoPieces.Tool(FluentIcons.Edit, Strings.T("Edit"), () => _ = EditAboutAsync(), width: 32, height: 32, size: 17);
        return page.Row("about", SettingsPage.Side(8, value, edit), under: () => _aboutUntil > 0 && (_aboutText.Length > 0 || _aboutEmoji.Length > 0)
            ? $"{Strings.T("Ends")}: {EndsText(DateTimeOffset.FromUnixTimeSeconds(_aboutUntil).LocalDateTime)}" : "").View;
    }

    /// <summary>WhatsApp has it now.</summary>
    private void ProfileSaved(string what)
    {
        Toast(what switch { "name" => Strings.T("Name saved."), "about" => Strings.T("About saved."), _ => Strings.T("Profile picture saved.") }, ToastKind.Success);
        if (what == "picture" && _me.Length > 0)
        {
            _hiResCache.Remove(_me);
            _meAvatar.Tag = null;
            if (_profilePicture is not null)
            {
                _profilePicture.Tag = null;
            }
        }
        if (_me.Length > 0)
        {
            Engine.GetAvatar(_me);
        }
    }

    /// <summary>What clicking our picture offers, as WhatsApp's menu.</summary>
    private MenuFlyout PictureMenu()
    {
        var menu = WindowMenu();
        bool has = _meAvatar.ProfilePicture is not null;
        void Add(string glyph, string text, Action click)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        if (has)
        {
            Add("\uE890", Strings.T("View photo"), () => ShowFullPicture(_me, _meName.Text, _meAvatar.ProfilePicture));
        }
        Add("\uE722", Strings.T("Take photo"), () => _ = TakeProfilePictureAsync());
        Add("\uE838", Strings.T("Upload photo"), () => _ = ChangePictureAsync());
        if (has)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("\uE74D", Strings.T("Remove photo"), () =>
            {
                _hiResCache.Remove(_me);
                _meAvatar.ProfilePicture = null;
                _meAvatar.Tag = null;
                if (_profilePicture is not null)
                {
                    _profilePicture.ProfilePicture = null;
                    _profilePicture.Tag = null;
                }
                _ = NavAvatarAsync("");
                Engine.SetPicture(null);
            });
        }
        return menu;
    }

    private async Task TakeProfilePictureAsync()
    {
        if (await TakePhotoAsync(Strings.T("Take a profile photo")) is { } file)
        {
            await SendPictureAsync(file);
        }
    }

    /// <summary>A picture, made square (its middle) and 640 pixels across,
    /// as WhatsApp keeps profile pictures, then sent.</summary>
    private async Task ChangePictureAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary, ViewMode = PickerViewMode.Thumbnail };
        foreach (string type in new[] { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".heic", ".tif", ".tiff" })
        {
            picker.FileTypeFilter.Add(type);
        }
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            await SendPictureAsync(file);
        }
    }

    /// <summary>The middle square of a picture, at most 640 pixels across,
    /// sent as our profile picture (or a group's icon when <paramref name="groupChat"/> is set).</summary>
    private Task SendPictureAsync(StorageFile file) => SendPictureForAsync(file, groupChat: null);

    private async Task SendPictureForAsync(StorageFile file, string? groupChat)
    {
        try
        {
            using IRandomAccessStream input = await file.OpenReadAsync();
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(input);
            uint side = Math.Min(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
            uint scaled = Math.Min(side, 640);
            string output = Path.Combine(Path.GetTempPath(), groupChat is null ? "WinZap profile picture.jpg" : $"WinZap group icon {Guid.NewGuid():N}.jpg");
            StorageFile target = await StorageFile.GetFileFromPathAsync(await CreateEmpty(output));
            using (IRandomAccessStream stream = await target.OpenAsync(FileAccessMode.ReadWrite))
            {
                // Upright first, then scaled so the short side is 640, then its middle.
                SoftwareBitmap pixels = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
                    ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
                BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
                encoder.SetSoftwareBitmap(pixels);
                uint width = (uint)((ulong)decoder.OrientedPixelWidth * scaled / side);
                uint height = (uint)((ulong)decoder.OrientedPixelHeight * scaled / side);
                encoder.BitmapTransform.ScaledWidth = width;
                encoder.BitmapTransform.ScaledHeight = height;
                encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
                encoder.BitmapTransform.Bounds = new BitmapBounds
                {
                    X = (width - scaled) / 2,
                    Y = (height - scaled) / 2,
                    Width = scaled,
                    Height = scaled,
                };
                await encoder.FlushAsync();
            }
            if (groupChat is not null)
            {
                Engine.SetGroupPicture(groupChat, output);
            }
            else
            {
                Engine.SetPicture(output);
            }
        }
        catch (Exception error)
        {
            Toast(Strings.T("That picture couldn't be used: ") + error.Message, ToastKind.Error);
        }
    }

    /// <summary>Our own picture arrived: the settings list's, the profile
    /// page's and the sidebar button's follow it, upgrading both large
    /// avatars to full resolution. Settings asks for it each time it is
    /// opened: one that is as it was stays as it is drawn.</summary>
    private async void SettingsAvatar(string path, bool changed)
    {
        int turn = ++_myPictureTurn;
        bool same = path == _myPicture && !changed && _meAvatar.ProfilePicture is not null;
        _myPicture = path;
        if (!same)
        {
            _ = NavAvatarAsync(path);
        }
        if (path.Length == 0)
        {
            _meAvatar.ProfilePicture = null;
            _meAvatar.Tag = null;
            if (_profilePicture is not null)
            {
                _profilePicture.ProfilePicture = null;
                _profilePicture.Tag = null;
            }
        }
        else
        {
            if (changed)
            {
                DropPicture(_me);
                _meAvatar.Tag = null;
                if (_profilePicture is not null)
                {
                    _profilePicture.Tag = null;
                }
            }
            ImageSource? small = same ? null : await Pictures.LoadReadyAsync(path, 320);
            if (turn != _myPictureTurn)
            {
                return;
            }
            Follow(_meAvatar);
            if (_profilePicture is not null)
            {
                Follow(_profilePicture);
            }

            void Follow(PersonPicture face)
            {
                if (small is not null && face.Tag is not "hires")
                {
                    CrossfadePicture(face, small, path, () => face.Tag is not "hires", anySize: true);
                }
                WantHiRes(_me, face);
            }
        }
    }

    /// <summary>The file of our own picture, as last told; and how often it
    /// was.</summary>
    private string _myPicture = "";
    private int _myPictureTurn;

    /// <summary>The last picture asked for stays, whichever is read first.</summary>
    private int _navAvatarTurn;

    /// <summary>The "Profile and settings" button shows our picture, cut
    /// round as WhatsApp's; its gear stays when there is none.</summary>
    private async Task NavAvatarAsync(string path)
    {
        if (!_navItems.TryGetValue("profile", out NavigationViewItem? item))
        {
            return;
        }
        int turn = ++_navAvatarTurn;
        if (path.Length == 0 || !File.Exists(path))
        {
            item.Icon = new FontIcon { Glyph = "\uE77B" };
            return;
        }
        try
        {
            CanvasDevice device = CanvasDevice.GetSharedDevice();
            using CanvasBitmap picture = await CanvasBitmap.LoadAsync(device, path);
            const float side = 64;
            using var target = new CanvasRenderTarget(device, side, side, 96);
            using (CanvasDrawingSession draw = target.CreateDrawingSession())
            {
                draw.Clear(Microsoft.UI.Colors.Transparent);
                float scale = side / (float)Math.Min(picture.Size.Width, picture.Size.Height);
                using var brush = new CanvasImageBrush(device, picture)
                {
                    Transform = System.Numerics.Matrix3x2.CreateScale(scale)
                        * System.Numerics.Matrix3x2.CreateTranslation(
                            (side - (float)picture.Size.Width * scale) / 2,
                            (side - (float)picture.Size.Height * scale) / 2),
                };
                draw.FillEllipse(side / 2, side / 2, side / 2, side / 2, brush);
            }
            using var stream = new InMemoryRandomAccessStream();
            await target.SaveAsync(stream, CanvasBitmapFileFormat.Png);
            stream.Seek(0);
            var image = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await image.SetSourceAsync(stream);
            if (turn != _navAvatarTurn)
            {
                return;
            }
            item.Icon = new ImageIcon { Source = image, Width = 24, Height = 24 };
        }
        catch (Exception)
        {
            // The gear, then.
        }
    }
}
