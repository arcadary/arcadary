using System.Net;
using System.Text.Json;

namespace Arcadary.Core;

public sealed partial class LanGameImportSession
{
    private int _libraryChanged;

    public bool TakeLibraryChange() => Interlocked.Exchange(ref _libraryChanged, 0) != 0;

    private async Task HandleLibraryAsync(HttpListenerContext context, string? path, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var response = context.Response;
        object? reply;
        try
        {
            switch ((request.HttpMethod, path))
            {
                case ("GET", "/api/library"):
                    var library = _core.ListLibraryGames(_device);
                    var favoriteKeys = _core.ReadFavorites(library);
                    reply = new
                    {
                        host = _names[0],
                        catalogEnabled = _core.CatalogConsent is true,
                        startAutomatically = _core.StartAddGamesAutomatically,
                        games = library.Select(game => Summary(game, favoriteKeys)).ToArray(),
                    };
                    _ = _core.RefreshLibraryCatalogAsync(library.Where(game => game.Catalog is null)
                        .Select(game => game.Default.LocalGame!).ToArray());
                    break;
                case ("GET", "/api/game"):
                    var opened = FindGame(request.QueryString["id"])?.Default.LocalGame;
                    if (opened is null)
                    {
                        response.StatusCode = 404;
                        return;
                    }
                    reply = await ReadDetailsAsync(opened, cancellationToken).ConfigureAwait(false);
                    break;
                case ("GET", "/api/picture"):
                    await WritePictureAsync(context, cancellationToken).ConfigureAwait(false);
                    return;
                case ("POST", "/api/favorite"):
                    var favorite = await ReadCommandAsync<FavoriteCommand>(request, cancellationToken).ConfigureAwait(false);
                    var favorites = FindGames(favorite?.Games);
                    if (favorites is null || favorite?.Favorite is not { } enabled)
                    {
                        response.StatusCode = 400;
                        return;
                    }
                    _core.SetFavorites(favorites, enabled);
                    Interlocked.Exchange(ref _libraryChanged, 1);
                    reply = new { };
                    break;
                case ("POST", "/api/remove"):
                    var remove = await ReadCommandAsync<RemoveCommand>(request, cancellationToken).ConfigureAwait(false);
                    if (remove?.Files is not { Length: > 0 } files || !files.All(GameChecksum.IsSha1))
                    {
                        response.StatusCode = 400;
                        return;
                    }
                    try
                    {
                        if (!_core.RemoveLibraryFiles(files))
                        {
                            response.StatusCode = 404;
                            return;
                        }
                    }
                    finally { Interlocked.Exchange(ref _libraryChanged, 1); }
                    reply = new { };
                    break;
                case ("POST", "/api/start-automatically"):
                    var setting = await ReadCommandAsync<AutoStartCommand>(request, cancellationToken).ConfigureAwait(false);
                    if (setting?.Enabled is not { } autoStart)
                    {
                        response.StatusCode = 400;
                        return;
                    }
                    _core.StartAddGamesAutomatically = autoStart;
                    reply = new { startAutomatically = autoStart };
                    break;
                default:
                    response.StatusCode = 404;
                    return;
            }
        }
        catch (Exception refusal) when (refusal is GameRunningException or LibraryPathRedirectedException)
        {
            await ReplyAsync(response, 409, new { error = refusal.Message }, cancellationToken).ConfigureAwait(false);
            return;
        }

        await ReplyAsync(response, 200, reply, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<T?> ReadCommandAsync<T>(HttpListenerRequest request, CancellationToken cancellationToken)
        where T : class
    {
        if (request.ContentLength64 is <= 0 or > 64 * 1024)
            return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(request.InputStream, Json, deadline.Token)
                .ConfigureAwait(false);
        }
        catch (JsonException) { return null; }
    }

    private NesGameDetails? FindGame(string? id) => GameChecksum.IsSha1(id)
        ? _core.ListLibraryGames(_device).FirstOrDefault(game => ContainsFile(game, id)) : null;

    private NesGameDetails[]? FindGames(string[]? ids)
    {
        if (ids is not { Length: > 0 } || !ids.All(GameChecksum.IsSha1))
            return null;
        var games = _core.ListLibraryGames(_device)
            .SelectMany(game => NesCore.OwnedFiles(game).Select(file => (file.FileSha1, Game: game)))
            .ToDictionary(pair => pair.FileSha1, pair => pair.Game, StringComparer.Ordinal);
        return ids.All(games.ContainsKey) ? ids.Select(id => games[id]).Distinct().ToArray() : null;
    }

    private static bool ContainsFile(NesGameDetails game, string? id) =>
        NesCore.OwnedFiles(game).Any(file => file.FileSha1 == id);

    private LibraryEntry Summary(NesGameDetails game, HashSet<string>? favorites)
    {
        var local = game.Default.LocalGame!;
        var owned = NesCore.OwnedFiles(game).ToArray();
        return new LibraryEntry(local.FileSha1, NesCore.InstalledMedia(game).Select(file => file.FileSha1).ToArray(),
            game.Title, game.System.LibraryGroup().Label(), owned.Select(file => file.System.LibraryGroup().Label()).Distinct().ToArray(),
            game.AllTimeRank?.Rank, game.Catalog?.Year ?? game.Default.Catalog?.Year,
            _device.ShowsVerification() ? game.ShowVerifiedChip : null, NesCore.IsFavorite(game, favorites), game.OwnedReleaseCount, owned.Sum(_core.LibraryFileSize),
            owned.Min(_core.AddedAt), PictureRoute(game.Catalog?.LibraryPictureFor(game.System)));
    }

    private async Task<object> ReadDetailsAsync(NesLibraryGame opened, CancellationToken cancellationToken)
    {
        var game = await _core.GetGameDetailsAsync(opened, _device, TimeSpan.FromSeconds(4),
            cancellationToken).ConfigureAwait(false);
        var summary = Summary(game, _core.ReadFavorites([game]));
        var catalog = game.Catalog;
        bool mixedSystems = game.Releases.Any(release => release.SystemLabel != game.Default.SystemLabel);
        return new
        {
            game = summary,
            catalogState = game.CatalogState.ToString(),
            verifiedCopy = game.Default.VerifiedCopy,
            verification = game.Default.DeviceResult,
            developer = catalog?.Developer,
            publisher = game.Default.Catalog?.Publisher,
            genre = catalog?.Genre,
            players = catalog?.Players,
            about = catalog?.About,
            impact = catalog?.Impact,
            significance = catalog?.Significance,
            pictures = (catalog?.GalleryPicturesFor(game.System) ?? []).Select(PictureRoute).ToArray(),
            releases = game.Releases.Where(release => release.OwnedFiles.Count > 0).Select(release => new
            {
                label = mixedSystems
                    ? $"{release.SystemLabel} · {release.Label}" : release.Label,
                isDefault = release == game.Default,
                verification = release.DeviceResult,
                files = release.OwnedFiles.Select(file => new
                {
                    id = file.FileSha1,
                    name = file.Title + file.DisplayExtension,
                    isDefault = release == game.Default && file == release.LocalGame,
                }),
            }),
        };
    }

    private string? PictureRoute(NesCatalogPicture? picture) =>
        picture?.Url is { } url && _core.GetCachedScreenshotPath(url) is { } path
            ? $"/api/picture?key={Path.GetFileName(path)}" : null;

    private async Task WritePictureAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        FileStream? stream;
        try
        {
            stream = _core.GetCachedPictureByKey(context.Request.QueryString["key"]) is { } path
                ? File.OpenRead(path) : null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // The media cache can evict the file between the lookup and the open.
            stream = null;
        }

        using var picture = stream;
        if (picture is null)
        {
            context.Response.StatusCode = 404;
            return;
        }
        context.Response.ContentType = Path.GetExtension(picture.Name) == ".webp" ? "image/webp" : "image/png";
        context.Response.ContentLength64 = picture.Length;
        await picture.CopyToAsync(context.Response.OutputStream, cancellationToken).ConfigureAwait(false);
    }

    private sealed record LibraryEntry(string Id, string[] Files, string Title, string System, string[] Systems, int? AllTimeRank, int? Year,
        bool? Verified, bool Favorite, int Releases, long SizeBytes, DateTimeOffset Added, string? Thumbnail);
    private sealed record FavoriteCommand(string[]? Games, bool? Favorite);
    private sealed record RemoveCommand(string[]? Files);
    private sealed record AutoStartCommand(bool? Enabled);
}
