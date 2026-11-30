using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Arcadary.Core;

internal sealed class NesCatalog : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly Uri _origin;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, CachedGame> _cache = new();

    internal NesCatalog(Uri origin, HttpMessageHandler? transport)
    {
        if (!origin.IsAbsoluteUri || origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length != 0)
            throw new ArgumentException("The catalog requires an HTTPS service origin.", nameof(origin));
        _origin = origin;
        _http = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 1024 * 1024,
        };
    }

    internal NesCatalogGame? GetCached(string fileSha1) => _cache.GetValueOrDefault(fileSha1)?.Game;

    internal async Task<NesCatalogGame?> FindAsync(NesIdentity identity, CancellationToken cancellationToken)
    {
        var file = await FindFileAsync(identity.FileSha1, cancellationToken).ConfigureAwait(false);
        bool isExact = file is not null;
        if (file is null && identity.FileSha1 != identity.CatalogSha1)
            file = await FindFileAsync(identity.CatalogSha1, cancellationToken).ConfigureAwait(false);

        if (file is null)
        {
            _cache.TryRemove(identity.FileSha1, out _);
            return null;
        }

        string gameId = file.GameId;
        var cached = _cache.GetValueOrDefault(identity.FileSha1);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_origin, $"/v1/games/{Uri.EscapeDataString(gameId)}.json"));
        if (cached is { ETag: { } tag } && cached.Game.GameId == gameId)
            request.Headers.IfNoneMatch.Add(tag);

        cancellationToken.ThrowIfCancellationRequested();
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            _cache.TryRemove(identity.FileSha1, out _);
            return null;
        }

        NesGameDetails details;
        var validator = response.Headers.ETag;
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            if (cached is null || request.Headers.IfNoneMatch.Count == 0)
                throw new InvalidDataException("Catalog returned 304 without a cached game document.");
            details = cached.Game.Details;
            validator ??= cached.ETag;
        }
        else
        {
            response.EnsureSuccessStatusCode();
            details = await ReadAsync<NesGameDetails>(response, cancellationToken).ConfigureAwait(false);
            // The serializer honors member nullability, but not the nullability of collection elements.
            if (details.Id != gameId || string.IsNullOrWhiteSpace(details.Title) ||
                details.Releases.Any(release => release is null || release.Files.Any(file => file is null)) ||
                details.Pictures.Any(picture => picture is null) ||
                details.Videos.Any(video => video is null || video.Chapters.Any(chapter => chapter is null)))
                throw new InvalidDataException("Unexpected catalog game document.");
        }

        var matchedRelease = details.Releases.FirstOrDefault(release =>
            release.System == "nes" && release.Files.Any(candidate => candidate.Sha1 == file.Sha1));
        var game = new NesCatalogGame(details, file.Status, isExact, matchedRelease);
        cancellationToken.ThrowIfCancellationRequested();
        _cache[identity.FileSha1] = new CachedGame(game, validator);
        return game;
    }

    private async Task<FileResponse?> FindFileAsync(string sha1, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var response = await _http.GetAsync(new Uri(_origin, $"/v1/files/{sha1}.json"), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        var file = await ReadAsync<FileResponse>(response, cancellationToken).ConfigureAwait(false);
        if (file.Sha1 != sha1 || file.System != "nes" || string.IsNullOrWhiteSpace(file.GameId) ||
            file.Status is not ("verified" or "unverified"))
            throw new InvalidDataException("The file response does not identify the requested NES checksum.");
        return file;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) where T : class
    {
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<T>(bytes, JsonOptions)
                ?? throw new InvalidDataException("The catalog response is empty.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The catalog response does not match its expected format.", error);
        }
    }

    public void Dispose() => _http.Dispose();

    private sealed record FileResponse(string Sha1, string System, string Status, string GameId);
    private sealed record CachedGame(NesCatalogGame Game, EntityTagHeaderValue? ETag);
}
