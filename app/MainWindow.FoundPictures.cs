using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

public sealed partial class MainWindow
{
    /// <summary>
    /// The pictures of messages a search found, in one chat or in all of
    /// them. What was found comes without them: they are asked for as their
    /// rows are made, all those of a moment at once, and those of rows no
    /// longer there aren't waited for.
    /// </summary>
    /// <param name="owner">Whose tiles these are, among those that wait for a file.</param>
    private sealed class FoundPictures(MainWindow window, string owner)
    {
        /// <summary>Each one's preview and file, once known.</summary>
        private readonly Dictionary<(string Chat, string Id), JsonElement> _known = new();
        private readonly Dictionary<(string Chat, string Id), (Image Image, int Pixels)> _waits = new();
        /// <summary>The picture last made for each: a row has one, and made
        /// again it has another, the one before it seen by nobody.</summary>
        private readonly Dictionary<(string Chat, string Id), Image> _images = new();
        private readonly HashSet<(string Chat, string Id)> _asked = new();
        /// <summary>They are asked for in a moment.</summary>
        private bool _soon;

        /// <summary>A picture that fills a square.</summary>
        /// <param name="round">A round video's: its circle reaches the square's
        /// edges, with black round it, so it is drawn a little larger.</param>
        public Image Make(string chat, string id, double side, bool round)
        {
            var image = new Image
            {
                Width = side,
                Height = side,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (round)
            {
                image.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
                image.RenderTransform = new ScaleTransform { ScaleX = 1.06, ScaleY = 1.06 };
            }
            (string, string) key = (chat, id);
            LetGo(key);
            _images[key] = image;
            Pictured.FadeIn(image);
            int pixels = (int)Math.Ceiling(side * 1.4 * (window.Content.XamlRoot?.RasterizationScale ?? 1));
            if (_known.TryGetValue(key, out JsonElement known))
            {
                Draw(image, key, known, pixels);
                return image;
            }
            _waits[key] = (image, pixels);
            if (!_soon)
            {
                // Once for all the rows being made now.
                _soon = true;
                window.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Ask);
            }
            return image;
        }

        private void LetGo((string Chat, string Id) key)
        {
            _waits.Remove(key);
            if (_images.Remove(key, out Image? before))
            {
                window.ForgetTile(before, key);
            }
        }

        /// <summary>Only these are among what was found now.</summary>
        public void KeepOnly(IEnumerable<(string Chat, string Id)> found)
        {
            if (_images.Count == 0)
            {
                return;
            }
            var kept = found.ToHashSet();
            foreach ((string, string) key in _images.Keys.Where(key => !kept.Contains(key)).ToList())
            {
                LetGo(key);
            }
        }

        /// <summary>The search is over.</summary>
        public void Clear()
        {
            window.ForgetTiles(owner);
            _images.Clear();
            _known.Clear();
            _waits.Clear();
            _asked.Clear();
        }

        private void Ask()
        {
            _soon = false;
            foreach (IGrouping<string, (string Chat, string Id)> chat in _waits.Keys.Where(_asked.Add).ToList().GroupBy(key => key.Chat))
            {
                Engine.GetFoundMedia(chat.Key, chat.Select(key => key.Id).ToList());
            }
        }

        /// <summary>The "found_media" event: those asked for from here.</summary>
        public void Arrived(string chat, JsonElement items)
        {
            foreach (JsonElement item in items.EnumerateArray())
            {
                (string, string) key = (chat, item.GetProperty("id").GetString() ?? "");
                if (!_asked.Contains(key))
                {
                    continue;
                }
                JsonElement known = _known[key] = item.Clone();
                if (_waits.Remove(key, out (Image Image, int Pixels) waiting))
                {
                    Draw(waiting.Image, key, known, waiting.Pixels);
                }
            }
        }

        private void Draw(Image image, (string Chat, string Id) key, JsonElement item, int pixels)
        {
            string kind = item.GetProperty("kind").GetString() ?? "", thumb = item.GetProperty("thumb").GetString() ?? "";
            if (kind is "image" or "video" or "ptv")
            {
                string path = item.GetProperty("media_path").GetString() ?? "";
                window.ShowTilePicture(image, key.Chat, key.Id, kind, path, thumb, MessageItem.CachedFileExists(path), pixels, owner, FileSizeOf(item));
            }
            else if (thumb.Length > 0)
            {
                _ = SetPreviewAsync(image, Convert.FromBase64String(thumb));
            }
        }
    }

    /// <summary>The "found_media" event.</summary>
    private void FoundMediaArrived(JsonElement json)
    {
        string chat = json.GetProperty("chat").GetString() ?? "";
        JsonElement items = json.GetProperty("items");
        _findPictures.Arrived(chat, items);
        _foundPictures.Arrived(chat, items);
        _starredAll.Pictures.Arrived(chat, items);
        _starredOne.Pictures.Arrived(chat, items);
    }
}
