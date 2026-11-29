using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Arcadary.Core;

/// <summary>Catalog details for a library file. A headerless match does not attest to the exact file.</summary>
public sealed record NesCatalogGame(string GameId, string Title, string FileStatus, bool IsExactFile, JsonElement Document);

internal sealed class NesCatalog : IDisposable
{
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

        string gameId = Required(file.Value, "game_id");
        string fileStatus = Required(file.Value, "status");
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

        JsonElement document;
        var validator = response.Headers.ETag;
        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            if (cached is null || request.Headers.IfNoneMatch.Count == 0)
                throw new InvalidDataException("Catalog returned 304 without a cached game document.");
            document = cached.Game.Document;
            validator ??= cached.ETag;
        }
        else
        {
            response.EnsureSuccessStatusCode();
            document = await ReadDocumentAsync(response, cancellationToken).ConfigureAwait(false);
            if (Required(document, "id") != gameId)
                throw new InvalidDataException("The game document has a different catalog ID.");
        }

        var game = new NesCatalogGame(gameId, Required(document, "title"), fileStatus, isExact, document);
        cancellationToken.ThrowIfCancellationRequested();
        _cache[identity.FileSha1] = new CachedGame(game, validator);
        return game;
    }

    private async Task<JsonElement?> FindFileAsync(string sha1, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var response = await _http.GetAsync(new Uri(_origin, $"/v1/files/{sha1}.json"), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        var file = await ReadDocumentAsync(response, cancellationToken).ConfigureAwait(false);
        if (Required(file, "sha1") != sha1 || Required(file, "system") != "nes")
            throw new InvalidDataException("The file response does not identify the requested NES checksum.");
        return file;
    }

    private static async Task<JsonElement> ReadDocumentAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<JsonElement>(bytes);
    }

    private static string Required(JsonElement item, string property) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text : throw new InvalidDataException($"Catalog resource lacks {property}.");

    public void Dispose() => _http.Dispose();

    private sealed record CachedGame(NesCatalogGame Game, EntityTagHeaderValue? ETag);
}
