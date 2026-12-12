using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

public partial class LibraryScreen
{
    private VBoxContainer _recentSection = null!;
    private Control _recent = null!;
    private Button? _recentCenter;
    private NesGameDetails[] _recentGames = [];
    private int _recentIndex;
    private CancellationTokenSource? _landscapeRequest;

    private Control BuildRecentSection()
    {
        _recentSection = Stack(14);
        var heading = Text("Recently played", 24, bold: true);
        heading.CustomMinimumSize = new Vector2(0, 31);
        _recentSection.AddChild(heading);
        _recent = new Control
        {
            Name = "RecentGames",
            CustomMinimumSize = new Vector2(0, 274),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _recent.VisibilityChanged += UpdateRecentArtwork;
        _recent.TreeExiting += () => _landscapeRequest?.Cancel();
        _recentSection.AddChild(_recent);
        return _recentSection;
    }

    private void RefreshRecentGames()
    {
        var previous = _recentGames.ElementAtOrDefault(_recentIndex);
        _recentGames = _listedGames.Where(game => game.LastPlayed.HasValue)
            .OrderByDescending(game => game.LastPlayed).ThenBy(TileName, StringComparer.Ordinal)
            .DistinctBy(TileName).Take(10).ToArray();
        _recentIndex = 0;
        if (previous is not null)
        {
            // A lookup can replace the checksum tile with one grouped catalog entry.
            string name = TileName(previous);
            string checksum = previous.Default.LocalGame!.FileSha1;
            _recentIndex = Math.Max(0, Array.FindIndex(_recentGames, game => TileName(game) == name ||
                NesCore.OwnedFiles(game).Any(file => file.FileSha1 == checksum)));
        }
        DrawRecent(0);
    }

    private bool MoveCarouselFocus(Side direction)
    {
        if (_recentCenter?.HasFocus() != true)
            return false;
        if (direction is Side.Left or Side.Right)
            MoveRecent(direction == Side.Left ? -1 : 1);
        else if (direction == Side.Bottom)
        {
            int column = Math.Min((GridColumns - 1) / 2, _games.GetChildCount() - 1);
            while (column >= 0 && _games.GetChild(column) is not Button)
                column--;
            if (column >= 0)
                _games.GetChild<Button>(column).GrabFocus();
        }
        return true;
    }

    private void MoveRecent(int step)
    {
        if (_recentGames.Length < 2)
            return;
        _recentIndex = (_recentIndex + step + _recentGames.Length) % _recentGames.Length;
        DrawRecent(step);
        _recentCenter!.GrabFocus();
    }

    private void DrawRecent(int step)
    {
        _landscapeRequest?.Cancel();
        _recentCenter = null;
        int count = _recentGames.Length;
        _recentSection.Visible = count != 0;
        if (step == 0)
            Clear(_recent);
        if (count == 0)
            return;

        // The same game can move between portrait and landscape. Keep its texture
        // visible until the replacement arrives, without caching offscreen covers.
        var previous = _recent.GetChildren().OfType<Button>().ToDictionary(tile => tile.Name);
        foreach (var tile in previous.Values)
            tile.Name = $"Old_{tile.Name}";

        // Put the unpaired neighbor on the right in a short, even-length history.
        int left = Math.Min(2, (count - 1) / 2);
        int right = Math.Min(2, count / 2);
        for (int slot = -left; slot <= right; slot++)
        {
            var game = _recentGames[(_recentIndex + slot + count) % count];
            var tile = AddTile(_recent, game, 0, 0, slot == 0 ? 23 : 15, slot);
            if (previous.TryGetValue(tile.Name, out var old))
                _tileCovers.Transfer(old, tile);
            tile.SetAnchorsPreset(LayoutPreset.Center);
            tile.ZIndex = slot == 0 ? 1 : 0;
            PositionRecentTile(tile, slot, step);
            if (slot == 0)
                _recentCenter = tile;
        }
        foreach (var old in previous.Values)
        {
            _recent.RemoveChild(old);
            old.QueueFree();
        }
        UpdateRecentArtwork();
    }

    private void UpdateRecentArtwork()
    {
        if (!_recent.IsVisibleInTree())
        {
            _landscapeRequest?.Cancel();
            return;
        }
        if (_recentCenter is { } tile &&
            _recentGames[_recentIndex].Catalog?.LandscapePicture?.Url is { } url &&
            _core.GetCachedScreenshotPath(url) is null)
            _ = LoadLandscapeAsync(tile, url);
    }

    private static void PositionRecentTile(Button tile, int slot, int step)
    {
        static (Rect2 Rect, float Opacity) Placement(int offset)
        {
            var (width, height, distance, opacity) = Math.Abs(offset) switch
            {
                0 => (594, 252, 0, 1f),
                1 => (157, 235, 395, 0.88f),
                2 => (135, 202, 548, 0.57f),
                _ => (118, 177, 704, 0f),
            };
            var size = new Vector2(width, height);
            return (new Rect2(new Vector2(Math.Sign(offset) * distance, 0) - size / 2, size), opacity);
        }

        var from = Placement(slot + step);
        var to = Placement(slot);
        void Place(float amount)
        {
            var start = from.Rect.Position.Lerp(to.Rect.Position, amount);
            var end = from.Rect.End.Lerp(to.Rect.End, amount);
            tile.OffsetLeft = start.X;
            tile.OffsetTop = start.Y;
            tile.OffsetRight = end.X;
            tile.OffsetBottom = end.Y;
            tile.Modulate = new Color(Colors.White, Mathf.Lerp(from.Opacity, to.Opacity, amount));
        }
        Place(step == 0 ? 1 : 0);
        if (step != 0)
            tile.CreateTween().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out)
                .TweenMethod(Callable.From<float>(Place), 0f, 1f, 0.24);
    }

    private async Task LoadLandscapeAsync(Button tile, string url)
    {
        // Keep the poster visible offline. Only the current center owns a landscape texture.
        using var request = new CancellationTokenSource();
        _landscapeRequest = request;
        try
        {
            if (await _core.GetScreenshotPathAsync(url, request.Token) is not null &&
                !request.IsCancellationRequested && _recentCenter == tile)
                _tileCovers.Refresh(tile);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or OperationCanceledException or ArgumentException) { }
        finally
        {
            if (_landscapeRequest == request)
                _landscapeRequest = null;
        }
    }
}
