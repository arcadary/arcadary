using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Arcadary.Core;

internal sealed class NesCatalog : IDisposable
{
    private const int MaxJsonBytes = 1024 * 1024;
    private const int MaxMediaBytes = 480 * 1024 * 1024;
    private const string MediaHost = "media.arcadary.org";
    private static readonly JsonSerializerOptions DocumentJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly Uri _origin;
    private readonly string _cacheDirectory;
    private readonly HttpClient _http;
    private readonly TimeSpan _mediaHeadersTimeout;
    private readonly TimeSpan _mediaInactivityTimeout;

    internal NesCatalog(Uri origin, string cacheDirectory, HttpMessageHandler? transport,
        TimeSpan? mediaHeadersTimeout = null, TimeSpan? mediaInactivityTimeout = null)
    {
        if (!origin.IsAbsoluteUri || origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length != 0)
            throw new ArgumentException("The catalog requires an HTTPS service origin.", nameof(origin));
        _origin = origin;
        _cacheDirectory = cacheDirectory;
        _mediaHeadersTimeout = mediaHeadersTimeout ?? TimeSpan.FromSeconds(60);
        _mediaInactivityTimeout = mediaInactivityTimeout ?? TimeSpan.FromSeconds(30);
        _http = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    }

    internal sealed record LookupResult(NesCatalogLookup? Lookup, bool FileNotFound = false);

    internal async Task<LookupResult> FindAsync(NesIdentity identity, CancellationToken cancellationToken)
    {
        var (match, cachedFile, fileNotFound) = await FindFileAsync(identity.FileSha1, cancellationToken).ConfigureAwait(false);
        if (match is null && identity.FileSha1 != identity.CatalogSha1)
        {
            var fallback = await FindFileAsync(identity.CatalogSha1, cancellationToken).ConfigureAwait(false);
            (match, cachedFile) = (fallback.Match, fallback.IsCached);
            fileNotFound &= fallback.NotFound;
        }

        if (match is null)
            return new LookupResult(null, fileNotFound);

        NesGamePage? game = null;
        bool cachedGame = false;
        if (match.GameId is { Length: > 0 } gameId)
        {
            (game, cachedGame, _) = await GetDocumentAsync<NesGamePage>(GameRoute(gameId), cancellationToken).ConfigureAwait(false);
            if (game is not null && game.Id != gameId)
                throw new InvalidDataException("The game document has a different catalog ID.");
        }

        return new LookupResult(new NesCatalogLookup(match, game, cachedFile || cachedGame, match.Sha1 == identity.FileSha1));
    }

    internal NesCatalogLookup? GetCached(NesIdentity identity)
    {
        var match = GetCachedMatch(identity);
        if (match is null)
            return null;

        var game = match.GameId is { Length: > 0 } gameId ? GetCachedDocument<NesGamePage>(GameRoute(gameId)) : null;
        return new NesCatalogLookup(match, game?.Id == match.GameId ? game : null,
            IsCached: true, IsExactFile: match.Sha1 == identity.FileSha1);
    }

    internal NesCatalogMatch? GetCachedMatch(NesIdentity identity) => GetCachedFile(identity.FileSha1) ??
        (identity.FileSha1 != identity.CatalogSha1 ? GetCachedFile(identity.CatalogSha1) : null);

    private async Task<(NesCatalogMatch? Match, bool IsCached, bool NotFound)> FindFileAsync(string sha1, CancellationToken cancellationToken)
    {
        var result = await GetDocumentAsync<NesCatalogMatch>(FileRoute(sha1), cancellationToken).ConfigureAwait(false);
        if (result.Value is { } match && !MatchesFile(match, sha1))
            throw new InvalidDataException("The file response does not identify the requested NES checksum.");
        return result;
    }

    private NesCatalogMatch? GetCachedFile(string sha1) =>
        GetCachedDocument<NesCatalogMatch>(FileRoute(sha1)) is { } match && MatchesFile(match, sha1) ? match : null;

    private static bool MatchesFile(NesCatalogMatch match, string sha1) => match.Sha1 == sha1 && match.System == "nes";

    private static string FileRoute(string sha1) => $"/v1/files/{NesCore.ValidateSha1(sha1)}.json";
    private static string GameRoute(string gameId) => $"/v1/games/{Uri.EscapeDataString(gameId)}.json";

    internal static bool TryGetMediaUri(string url, [NotNullWhen(true)] out Uri? uri) =>
        Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host == MediaHost && uri.IsDefaultPort &&
        uri.GetComponents(UriComponents.UserInfo | UriComponents.KeepDelimiter, UriFormat.UriEscaped).Length == 0;

    internal string? GetCachedScreenshotPath(string url)
    {
        if (!TryGetScreenshotUri(url, out var uri))
            return null;

        string path = MediaPath(uri, "media", ".png");
        return File.Exists(path) ? path : null;
    }

    internal Task<string?> GetScreenshotPathAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetScreenshotUri(url, out var uri))
            throw new ArgumentException("Expected a PNG screenshot URL on the Arcadary media origin.", nameof(url));

        return DownloadMediaAsync(uri, MediaPath(uri, "media", ".png"), cancellationToken);
    }

    internal async Task<string?> GetMediaPathAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetMediaUri(url, out var uri))
            throw new ArgumentException("Expected an HTTPS URL on the Arcadary media origin without credentials.", nameof(url));

        string extension = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        string path = extension == ".webm"
            ? MediaPath(uri, "videos", extension)
            : MediaPath(uri, "media", extension == ".png" ? extension : "");
        return await DownloadMediaAsync(uri, path, cancellationToken).ConfigureAwait(false);
    }

    private static bool TryGetScreenshotUri(string url, [NotNullWhen(true)] out Uri? uri) =>
        TryGetMediaUri(url, out uri) && Path.GetExtension(uri.AbsolutePath).Equals(".png", StringComparison.OrdinalIgnoreCase);

    private string MediaPath(Uri uri, string directory, string extension) =>
        Path.Combine(_cacheDirectory, directory, CacheKey(uri) + extension);

    private async Task<string?> DownloadMediaAsync(Uri uri, string path, CancellationToken cancellationToken)
    {
        if (File.Exists(path))
            return path;

        using var headersDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headersDeadline.CancelAfter(_mediaHeadersTimeout);
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, headersDeadline.Token).ConfigureAwait(false);
        headersDeadline.CancelAfter(Timeout.InfiniteTimeSpan);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("Unexpected catalog media response.", null, response.StatusCode);
        await AtomicFile.WriteNewAsync(path,
            file => CopyResponseAsync(response.Content, file, MaxMediaBytes, cancellationToken, _mediaInactivityTimeout),
            cancellationToken).ConfigureAwait(false);
        return path;
    }

    private async Task<(T? Value, bool IsCached, bool NotFound)> GetDocumentAsync<T>(string route, CancellationToken cancellationToken)
        where T : class
    {
        var uri = new Uri(_origin, route);
        string path = DocumentCachePath(uri);
        using var cache = OpenCachedDocument(path);
        var cachedTag = ReadCachedTag(cache);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (cachedTag is not null)
            request.Headers.IfNoneMatch.Add(cachedTag);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        HttpStatusCode status;
        EntityTagHeaderValue? tag;
        byte[]? body = null;
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            status = response.StatusCode;
            tag = response.Headers.ETag;
            if (status == HttpStatusCode.OK)
            {
                using var buffer = new MemoryStream();
                await CopyResponseAsync(response.Content, buffer, MaxJsonBytes, deadline.Token).ConfigureAwait(false);
                body = buffer.ToArray();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ReadOfflineDocument<T>(cache);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if ((int)status is >= 500 and <= 599)
            return ReadOfflineDocument<T>(cache);
        if (status == HttpStatusCode.NotFound)
        {
            try { File.Delete(path); }
            catch (DirectoryNotFoundException) { }
            return (null, false, true);
        }
        if (status == HttpStatusCode.NotModified)
        {
            if (cachedTag is null || (tag is not null && tag.Tag != cachedTag.Tag))
                throw new InvalidDataException("Catalog returned 304 without a matching cached response.");
            var cached = ReadCachedDocument<T>(cache)
                ?? throw new InvalidDataException("Catalog returned 304 without a readable cached response.");
            return (cached, false, false);
        }
        if (body is null)
            throw new HttpRequestException("Unexpected catalog response.", null, status);

        var document = JsonSerializer.Deserialize<JsonElement>(body);
        var value = document.Deserialize<T>(DocumentJson) ?? throw new JsonException("Expected a catalog document.");
        // The first line holds the ETag and the rest of the entry holds the JSON response.
        AtomicFile.Write(path, Encoding.UTF8.GetBytes($"{tag}\n{document.GetRawText()}"));
        return (value, false, false);
    }

    private string DocumentCachePath(Uri uri) => Path.Combine(_cacheDirectory, "documents", CacheKey(uri) + ".cache");

    private T? GetCachedDocument<T>(string route) where T : class
    {
        using var cache = OpenCachedDocument(DocumentCachePath(new Uri(_origin, route)));
        ReadCachedTag(cache);
        return ReadCachedDocument<T>(cache);
    }

    private static StreamReader? OpenCachedDocument(string path)
    {
        try
        {
            return new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static EntityTagHeaderValue? ReadCachedTag(StreamReader? cache)
    {
        try
        {
            EntityTagHeaderValue.TryParse(cache?.ReadLine(), out var tag);
            return tag == EntityTagHeaderValue.Any ? null : tag;
        }
        catch (IOException) { return null; }
    }

    private static T? ReadCachedDocument<T>(StreamReader? cache) where T : class
    {
        if (cache is null)
            return null;
        try { return JsonSerializer.Deserialize<T>(cache.ReadToEnd(), DocumentJson); }
        catch (IOException) { }
        catch (JsonException) { }
        return null;
    }

    private static (T? Value, bool IsCached, bool NotFound) ReadOfflineDocument<T>(StreamReader? cache) where T : class
    {
        var value = ReadCachedDocument<T>(cache);
        return (value, value is not null, false);
    }

    private static string CacheKey(Uri uri) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));

    private static async Task CopyResponseAsync(HttpContent content, Stream destination, int maxBytes,
        CancellationToken cancellationToken, TimeSpan? inactivityTimeout = null)
    {
        if (content.Headers.ContentLength > maxBytes)
            throw new InvalidDataException("Catalog response exceeds the size limit.");

        using var inactivity = inactivityTimeout.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        var readTimeout = inactivityTimeout ?? Timeout.InfiniteTimeSpan;
        var readToken = inactivity?.Token ?? cancellationToken;
        inactivity?.CancelAfter(readTimeout);
        using var source = await content.ReadAsStreamAsync(readToken).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        while (true)
        {
            inactivity?.CancelAfter(readTimeout);
            int count = await source.ReadAsync(buffer, readToken).ConfigureAwait(false);
            inactivity?.CancelAfter(Timeout.InfiniteTimeSpan);
            readToken.ThrowIfCancellationRequested();
            if (count == 0)
                break;
            maxBytes -= count;
            if (maxBytes < 0)
                throw new InvalidDataException("Catalog response exceeds the size limit.");
            await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose() => _http.Dispose();
}
