using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

// A button may live for the whole library visit. Its texture lives only near the viewport.
internal sealed class LibraryArtwork
{
    private sealed class Tile(Button button, string? preferred, string? poster, TextureRect art)
    {
        internal readonly string? Preferred = preferred, Poster = poster;
        internal bool Requested;
        private ImageTexture? _texture;
        private bool _placeholder;

        internal void MoveTo(Tile next)
        {
            if (_texture is null)
                return;
            // Rapid steps can move a temporary poster again before its decode finishes.
            next.Requested = !_placeholder && Requested && Preferred == next.Preferred && Poster == next.Poster;
            next.Set(_texture, placeholder: !next.Requested);
            _texture = null; // TreeExiting must not dispose the new owner's image.
        }

        internal void Set(ImageTexture? texture, bool placeholder = false)
        {
            _placeholder = placeholder;
            art.Texture = texture;
            button.Text = texture is null ? button.AccessibilityName : string.Empty;
            _texture?.Dispose();
            _texture = texture;
        }
    }

    private readonly Dictionary<Button, Tile> _tiles = [];
    private readonly HashSet<Tile> _visible = [], _previous = [];
    private int _decoding;

    // Invalidate pending decodes before replacing the library snapshot. Individual
    // filter and tab changes still release their own tiles through TreeExiting.
    internal void Clear()
    {
        _visible.Clear();
        _previous.Clear();
        _tiles.Clear();
    }

    internal void Transfer(Button previous, Button next)
    {
        if (_tiles.TryGetValue(previous, out var from) && _tiles.TryGetValue(next, out var to))
        {
            from.MoveTo(to);
            _previous.Add(to);
        }
    }

    internal void Refresh(Button button)
    {
        if (_tiles.TryGetValue(button, out var tile))
            tile.Requested = false;
    }

    internal void Add(Button button, string? preferred, string? poster)
    {
        var art = TileArtwork(null, glow: false);
        button.AddChild(art);
        art.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var tile = new Tile(button, preferred, poster, art);
        _tiles.Add(button, tile);
        button.TreeExiting += () =>
        {
            _tiles.Remove(button);
            _visible.Remove(tile);
            _previous.Remove(tile);
            tile.Set(null);
        };
    }

    internal void Update(NesCore core, ScrollContainer scroll, GridContainer grid, Control? recent, int stride)
    {
        _visible.Clear();
        if (grid.IsVisibleInTree())
        {
            if (recent is not null && recent.IsVisibleInTree())
                Include(recent, 0, recent.GetChildCount());
            // The six-column grid has fixed-height rows. Keep one extra row on either edge.
            float top = scroll.GlobalPosition.Y - grid.GlobalPosition.Y;
            int first = Math.Max(0, Mathf.FloorToInt(top / stride) - 1);
            int end = Mathf.CeilToInt((top + scroll.Size.Y) / stride) + 1;
            Include(grid, first * grid.Columns, Math.Min(grid.GetChildCount(), end * grid.Columns));
        }
        foreach (var tile in _previous)
        {
            if (_visible.Contains(tile))
                continue;
            tile.Set(null);
            tile.Requested = false;
        }
        _previous.Clear();
        foreach (var tile in _visible)
        {
            _previous.Add(tile);
            if (!tile.Requested && _decoding < 2)
            {
                tile.Requested = true;
                _ = LoadAsync(core, tile);
            }
        }
    }

    private void Include(Control shelf, int first, int end)
    {
        for (int i = first; i < end; i++)
            if (shelf.GetChild(i) is Button button && _tiles.TryGetValue(button, out var tile))
                _visible.Add(tile);
    }

    private async Task LoadAsync(NesCore core, Tile tile)
    {
        _decoding++;
        try
        {
            using var image = await Task.Run(() => Thumbnail(core, tile.Preferred, 960) ?? Thumbnail(core, tile.Poster, 480));
            if (image is not null && _visible.Contains(tile))
                tile.Set(ImageTexture.CreateFromImage(image));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            GD.PushWarning(error.Message);
        }
        finally { _decoding--; }
    }

    private static Image? Thumbnail(NesCore core, string? url, int longest)
    {
        if (url is null || core.GetCachedScreenshotPath(url) is not { } path || ReadArtwork(path) is not { } image)
            return null;
        FitArtwork(image, longest);
        image.GenerateMipmaps();
        return image;
    }
}
