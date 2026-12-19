using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Arcadary.Core;

internal sealed class NesCatalog : IDisposable
{
    private const int UnreadableDocumentWarning = 1;
    private const int InvalidDocumentWarning = 2;
    private const int MediaEvictionWarning = 4;
    private int _cacheWarnings;

    private const int MaxJsonBytes = 1024 * 1024;
    private const int MaxRecordingBytes = 8 * 1024 * 1024;
    private const int MaxVideoBytes = 480 * 1024 * 1024;
    private const long DefaultMediaCacheBytes = 500_000_000;
    private const string MediaHost = "media.arcadary.org";
    internal const string MediaDirectory = "media";
    internal const string VideoDirectory = "videos";
    internal const string DocumentsDirectory = "documents";
    internal const string RecordingsDirectory = "recordings";
    internal const string GameFilesDirectory = "game-files";
    private static readonly JsonSerializerOptions DocumentJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly Uri _origin;
    private readonly string _cacheDirectory;
    private readonly HttpClient _http;
    private readonly TimeSpan _mediaHeadersTimeout;
    private readonly TimeSpan _mediaInactivityTimeout;
    private readonly long _mediaCacheBytes;
    private readonly object _mediaGate = new();
    private readonly Dictionary<string, int> _protectedMedia = new(StringComparer.Ordinal);
    private HashSet<string>? _retainedArtwork;
    private bool _mediaNeedsTrim = true;

    internal NesCatalog(Uri origin, string cacheDirectory, HttpMessageHandler? transport,
        TimeSpan? mediaHeadersTimeout = null, TimeSpan? mediaInactivityTimeout = null,
        long mediaCacheBytes = DefaultMediaCacheBytes)
    {
        if (!origin.IsAbsoluteUri || origin.Scheme != Uri.UriSchemeHttps || origin.UserInfo.Length != 0)
            throw new ArgumentException("The catalog requires an HTTPS service origin.", nameof(origin));
        ArgumentOutOfRangeException.ThrowIfNegative(mediaCacheBytes);
        _origin = origin;
        _cacheDirectory = Path.GetFullPath(cacheDirectory);
        _mediaHeadersTimeout = mediaHeadersTimeout ?? TimeSpan.FromSeconds(60);
        _mediaInactivityTimeout = mediaInactivityTimeout ?? TimeSpan.FromSeconds(30);
        _mediaCacheBytes = mediaCacheBytes;
        _http = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    }

    internal sealed record LookupResult(NesCatalogLookup? Lookup, bool FileNotFound = false);

    internal async Task<LookupResult> FindAsync(NesIdentity identity, CancellationToken cancellationToken)
    {
        var (match, cachedFile, fileNotFound) = await FindFileAsync(identity.FileSha1, identity.System, cancellationToken).ConfigureAwait(false);
        if (match is null && identity.FileSha1 != identity.CatalogSha1)
        {
            var fallback = await FindFileAsync(identity.CatalogSha1, identity.System, cancellationToken).ConfigureAwait(false);
            (match, cachedFile) = (fallback.Match, fallback.IsCached);
            fileNotFound &= fallback.NotFound;
        }

        if (match is null)
            return new LookupResult(null, fileNotFound);

        NesGamePage? game = null;
        bool cachedGame = false;
        if (match.GameId is { Length: > 0 } gameId)
            (game, cachedGame, _) = await RefreshGameAsync(gameId, cancellationToken).ConfigureAwait(false);

        return new LookupResult(new NesCatalogLookup(match, game, cachedFile || cachedGame, match.Sha1 == identity.FileSha1));
    }

    internal async Task<(NesGamePage? Game, bool IsCached, bool Changed)> RefreshGameAsync(string gameId, CancellationToken cancellationToken)
    {
        var (game, cached, _, changed) = await GetDocumentAsync<NesGamePage>(GameRoute(gameId),
            page => page.Id == gameId, cancellationToken).ConfigureAwait(false);
        if (game is not null)
            IndexGameFiles(gameId, game, overwrite: true);

        return (game, cached, changed);
    }

    internal NesCatalogLookup? GetCached(NesIdentity identity)
    {
        var match = GetCachedMatch(identity);
        if (match?.Sha1 != identity.FileSha1 && FindInCachedGame(identity.FileSha1, identity.System) is { } exact)
            return exact with { IsExactFile = true };
        if (match is null)
            return identity.FileSha1 != identity.CatalogSha1 ? FindInCachedGame(identity.CatalogSha1, identity.System) : null;

        var game = match.GameId is { Length: > 0 } gameId ? GetCachedDocument<NesGamePage>(GameRoute(gameId)) : null;
        if (game?.Id is { } id && id == match.GameId)
            IndexGameFiles(id, game, overwrite: false);
        return new NesCatalogLookup(match, game?.Id == match.GameId ? game : null,
            IsCached: true, IsExactFile: match.Sha1 == identity.FileSha1);
    }

    internal NesCatalogMatch? GetCachedMatch(NesIdentity identity) => GetCachedFile(identity.FileSha1, identity.System) ??
        (identity.FileSha1 != identity.CatalogSha1 ? GetCachedFile(identity.CatalogSha1, identity.System) : null);

    internal async Task<LookupResult> FindExactFileAsync(string sha1, CancellationToken cancellationToken)
    {
        var (match, cached, notFound, _) = await GetDocumentAsync<NesCatalogMatch>(FileRoute(sha1),
            file => file.Sha1 == sha1 && !string.IsNullOrWhiteSpace(file.System), cancellationToken).ConfigureAwait(false);
        return new LookupResult(match is null ? null : new NesCatalogLookup(match, null, cached, IsExactFile: true), notFound);
    }

    internal string? GetCachedExactSystem(string sha1)
    {
        var match = GetCachedDocument<NesCatalogMatch>(FileRoute(sha1));
        if (match?.Sha1 == sha1 && !string.IsNullOrWhiteSpace(match.System))
            return match.System;
        return FindInCachedGame(sha1, GameSystem.Atari7800)?.File.System ??
            FindInCachedGame(sha1, GameSystem.Atari2600)?.File.System;
    }

    internal NesGamePage? GetCachedGamePage(string gameId) =>
        GetCachedDocument<NesGamePage>(GameRoute(gameId)) is { } game && game.Id == gameId ? game : null;

    // A game document can identify the other owned releases even after the copy that fetched it is removed.
    private string GameFileIndexPath(string sha1) => Path.Combine(_cacheDirectory, GameFilesDirectory, sha1);

    private void IndexGameFiles(string gameId, NesGamePage game, bool overwrite)
    {
        byte[] value = Encoding.UTF8.GetBytes(gameId);
        foreach (var release in game.Releases ?? [])
        {
            if (!GameSystems.IsSupported(release?.System))
                continue;
            foreach (var file in release!.Files ?? [])
            {
                if (file?.Sha1 is not { } sha1 || !GameChecksum.IsSha1(sha1))
                    continue;
                try
                {
                    string path = GameFileIndexPath(sha1);
                    if (!overwrite || !File.Exists(path) || File.ReadAllText(path) != gameId)
                        AtomicFile.Write(path, value, overwrite);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private NesCatalogLookup? FindInCachedGame(string sha1, GameSystem system)
    {
        string id;
        try { id = File.ReadAllText(GameFileIndexPath(GameChecksum.ValidateSha1(sha1))); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        var game = GetCachedDocument<NesGamePage>(GameRoute(id));
        if (game?.Id != id)
            return null;
        foreach (var release in game.Releases ?? [])
        {
            if (release?.System != system.Key())
                continue;
            if (release.Files?.FirstOrDefault(file => file?.Sha1 == sha1) is { } file)
                return new NesCatalogLookup(new NesCatalogMatch(sha1, file.Status, release.System, release.Region, release.Revision, id),
                    game, IsCached: true);
        }
        return null;
    }

    private async Task<(NesCatalogMatch? Match, bool IsCached, bool NotFound)> FindFileAsync(string sha1, GameSystem system,
        CancellationToken cancellationToken)
    {
        var result = await GetDocumentAsync<NesCatalogMatch>(FileRoute(sha1),
            file => MatchesFile(file, sha1, system), cancellationToken).ConfigureAwait(false);
        return (result.Value, result.IsCached, result.NotFound);
    }

    private NesCatalogMatch? GetCachedFile(string sha1, GameSystem system) =>
        GetCachedDocument<NesCatalogMatch>(FileRoute(sha1)) is { } match && MatchesFile(match, sha1, system) ? match : null;

    private static bool MatchesFile(NesCatalogMatch match, string sha1, GameSystem system) =>
        match.Sha1 == sha1 && match.System == system.Key();

    internal async Task<NesRecording> GetRecordingAsync(string id, CancellationToken cancellationToken)
    {
        var uri = new Uri(_origin, $"/v1/recordings/{Uri.EscapeDataString(id)}.json");
        string path = Path.Combine(_cacheDirectory, RecordingsDirectory, CacheKey(uri) + ".json");
        // A recording never changes under its ID, so a stored copy needs no request.
        try { return NesRecording.Parse(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false), id); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("Unexpected recording response.", null, response.StatusCode);
        using var buffer = new MemoryStream();
        await CopyResponseAsync(response.Content, buffer, MaxRecordingBytes, deadline.Token).ConfigureAwait(false);
        byte[] body = buffer.ToArray();
        var recording = NesRecording.Parse(body, id);
        AtomicFile.Write(path, body);
        return recording;
    }

    private static string FileRoute(string sha1) => $"/v1/files/{GameChecksum.ValidateSha1(sha1)}.json";
    private static string GameRoute(string gameId) => $"/v1/games/{Uri.EscapeDataString(gameId)}.json";

    internal static bool TryGetMediaUri(string url, [NotNullWhen(true)] out Uri? uri) =>
        Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host == MediaHost && uri.IsDefaultPort &&
        uri.GetComponents(UriComponents.UserInfo | UriComponents.KeepDelimiter, UriFormat.UriEscaped).Length == 0;

    internal string? GetCachedScreenshotPath(string url) => TryGetScreenshotUri(url, out var uri)
        ? GetCachedPictureByKey(Path.GetFileName(MediaPath(uri))) : null;

    internal async Task<string> GetScreenshotPathAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetScreenshotUri(url, out var uri))
            throw new ArgumentException("Expected a PNG or WebP picture URL on the Arcadary media origin.", nameof(url));

        var media = await AcquireMediaAsync(uri, cancellationToken).ConfigureAwait(false);
        return media.ReleasePath();
    }

    internal async Task<string> GetMediaPathAsync(string url, CancellationToken cancellationToken)
    {
        var media = await AcquireMediaAsync(url, cancellationToken).ConfigureAwait(false);
        return media.ReleasePath();
    }

    internal Task<MediaLease> AcquireMediaAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetMediaUri(url, out var uri))
            throw new ArgumentException("Expected an HTTPS URL on the Arcadary media origin without credentials.", nameof(url));

        return AcquireMediaAsync(uri, cancellationToken);
    }

    private static bool TryGetScreenshotUri(string url, [NotNullWhen(true)] out Uri? uri) =>
        TryGetMediaUri(url, out uri) && Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".png" or ".webp";

    private async Task<MediaLease> AcquireMediaAsync(Uri uri, CancellationToken cancellationToken)
    {
        string path = MediaPath(uri);
        var lease = ReserveMedia(path);
        try
        {
            if (TryTouchCachedMedia(path))
                return lease;

            using var headersDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headersDeadline.CancelAfter(_mediaHeadersTimeout);
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, headersDeadline.Token).ConfigureAwait(false);
            headersDeadline.CancelAfter(Timeout.InfiniteTimeSpan);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException("Unexpected catalog media response.", null, response.StatusCode);
            await AtomicFile.WriteNewAsync(path,
                file => CopyResponseAsync(response.Content, file,
                    Path.GetExtension(path) is ".webp" or ".png" ? ArtworkFile.MaxBytes : MaxVideoBytes,
                    cancellationToken, _mediaInactivityTimeout),
                cancellationToken).ConfigureAwait(false);
            lock (_mediaGate)
            {
                TouchMedia(path);
                TrimMediaCache();
            }
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private MediaLease ReserveMedia(string path)
    {
        // Reserve the path before looking it up or publishing it. A trim can run during either step.
        lock (_mediaGate)
        {
            bool wasIdle = _protectedMedia.Count == 0;
            _protectedMedia.TryGetValue(path, out int holders);
            _protectedMedia[path] = holders + 1;
            if (wasIdle && _mediaNeedsTrim)
                TrimMediaCache();
            return new MediaLease(this, path);
        }
    }

    private void ReleaseMedia(string path, bool trim)
    {
        lock (_mediaGate)
        {
            int holders = _protectedMedia[path];
            if (holders > 1)
            {
                _protectedMedia[path] = holders - 1;
                return;
            }
            _protectedMedia.Remove(path);
            if (trim && _mediaNeedsTrim)
                TrimMediaCache(releasedPath: path);
        }
    }

    private static bool TryTouchCachedMedia(string path)
    {
        if (!File.Exists(path))
            return false;
        TouchMedia(path);
        return true;
    }

    private static void TouchMedia(string path)
    {
        try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal long MediaCacheLimitBytes => _mediaCacheBytes;

    internal long ClearCachedVideos() => ClearMediaCache(VideoDirectory);

    internal long ClearCachedPictures() => ClearMediaCache(MediaDirectory);

    private long ClearMediaCache(string directory)
    {
        lock (_mediaGate)
        {
            long freed = 0;
            foreach (var file in CachedMediaFiles(directory))
            {
                if (_protectedMedia.ContainsKey(file.FullName))
                    continue;
                try
                {
                    long length = file.Length;
                    file.Delete();
                    freed += length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            TrimMediaCache(evict: false);
            return freed;
        }
    }

    private IEnumerable<FileInfo> CachedMediaFiles(string directory)
    {
        var cache = new DirectoryInfo(_cacheDirectory);
        var media = new DirectoryInfo(Path.Combine(_cacheDirectory, directory));
        try
        {
            if (cache.LinkTarget is not null || cache.Parent?.LinkTarget is not null || media.LinkTarget is not null)
                return [];
            // Other downloads can still be writing their temporary files.
            return media.GetFiles("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
                .Where(file => !file.Extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private void TrimMediaCache(string? releasedPath = null, bool evict = true)
    {
        long bytes = 0;
        var entries = new List<(string Path, long Length, DateTime LastUsed)>();
        foreach (var directory in new[] { MediaDirectory, VideoDirectory })
        {
            foreach (var file in CachedMediaFiles(directory))
            {
                try
                {
                    long length = file.Length;
                    if (evict && (releasedPath is null || file.FullName == releasedPath) && !_protectedMedia.ContainsKey(file.FullName))
                        entries.Add((file.FullName, length, file.LastWriteTimeUtc));
                    bytes += length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        _mediaNeedsTrim = bytes > _mediaCacheBytes;
        if (!_mediaNeedsTrim || !evict)
            return;
        _retainedArtwork ??= ReadRetainedArtwork();
        // Prefer keeping library art, but never exempt it from the disk budget.
        foreach (var entry in entries.OrderBy(entry => _retainedArtwork.Contains(entry.Path)).ThenBy(entry => entry.LastUsed))
        {
            try { File.Delete(entry.Path); }
            catch (FileNotFoundException) { continue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                WarnAboutCache(MediaEvictionWarning, "Arcadary could not evict an entry from the media cache.");
                continue;
            }
            bytes -= entry.Length;
            if (bytes <= _mediaCacheBytes)
            {
                _mediaNeedsTrim = false;
                break;
            }
        }
    }

    private HashSet<string> ReadRetainedArtwork()
    {
        var artwork = new HashSet<string>(StringComparer.Ordinal);
        var directory = new DirectoryInfo(DocumentsPath);
        FileInfo[] files;
        try
        {
            if (directory.LinkTarget is not null)
                return artwork;
            files = directory.GetFiles("*.cache");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return artwork; }

        foreach (var file in files)
        {
            try
            {
                if (file.LinkTarget is not null || file.Length > MaxJsonBytes + 1024)
                    continue;
                using var cache = OpenCachedDocument(file.FullName);
                ReadCachedTag(cache);
                if (ReadCachedDocument<NesGamePage>(cache) is not { Id.Length: > 0 } game ||
                    file.FullName != DocumentCachePath(new Uri(_origin, GameRoute(game.Id))))
                    continue;

                Keep(game.CoverPicture?.Url);
                foreach (var picture in game.Pictures ?? [])
                    if (picture?.Kind is "title" or "poster")
                        Keep(picture.Url);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return artwork;

        void Keep(string? url)
        {
            if (url is not null && TryGetScreenshotUri(url, out var uri))
                artwork.Add(MediaPath(uri));
        }
    }

    internal string? GetCachedPictureByKey(string? key)
    {
        if (key is null || key.Length < 64 || key[64..] is not (".png" or ".webp") ||
            key.AsSpan(0, 64).ContainsAnyExcept("0123456789abcdef"))
            return null;
        string directory = Path.Combine(_cacheDirectory, MediaDirectory);
        string path = Path.Combine(directory, key);
        using var media = ReserveMedia(path);
        if (!File.Exists(path) || new DirectoryInfo(_cacheDirectory).LinkTarget is not null ||
            new DirectoryInfo(directory).LinkTarget is not null || new FileInfo(path).LinkTarget is not null)
            return null;
        TouchMedia(path);
        return media.ReleasePath();
    }

    private string MediaPath(Uri uri)
    {
        // Keep the formats used by the launcher recognizable to its local media loaders.
        string extension = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        string directory = extension == ".webm" ? VideoDirectory : MediaDirectory;
        return Path.Combine(_cacheDirectory, directory, CacheKey(uri) + (extension is ".png" or ".webp" or ".webm" ? extension : ""));
    }

    private async Task<(T? Value, bool IsCached, bool NotFound, bool Changed)> GetDocumentAsync<T>(string route,
        Func<T, bool> matches, CancellationToken cancellationToken, bool revalidate = true)
        where T : class
    {
        var uri = new Uri(_origin, route);
        string path = DocumentCachePath(uri);
        using var cache = OpenCachedDocument(path);
        var cachedTag = ReadCachedTag(cache);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (revalidate && cachedTag is not null)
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
            return ReadOfflineDocument(cache, matches);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if ((int)status is >= 500 and <= 599)
            return ReadOfflineDocument(cache, matches);
        if (status == HttpStatusCode.NotFound)
        {
            StoreCachedDocument<T>(path, null, changed: cache is not null);
            return (null, false, true, cache is not null);
        }
        if (status == HttpStatusCode.NotModified)
        {
            if (!revalidate || cachedTag is null || (tag is not null && tag.Tag != cachedTag.Tag))
                throw new InvalidDataException("Catalog returned 304 without a matching cached response.");
            if (ReadCachedDocument<T>(cache) is { } cached && matches(cached))
                return (cached, false, false, false);
            // Recover from a damaged body or an older mismatched cache entry without its validator.
            return await GetDocumentAsync(route, matches, cancellationToken, revalidate: false).ConfigureAwait(false);
        }
        if (body is null)
            throw new HttpRequestException("Unexpected catalog response.", null, status);

        var document = JsonSerializer.Deserialize<JsonElement>(body);
        var value = document.Deserialize<T>(DocumentJson) ?? throw new JsonException("Expected a catalog document.");
        if (!matches(value))
            throw new InvalidDataException("The catalog response does not match the requested document.");
        // The first line holds the ETag and the rest of the entry holds the JSON response.
        var json = document.GetRawText();
        bool changed = cache?.ReadToEnd() != json;
        if (changed || tag?.ToString() != cachedTag?.ToString())
            StoreCachedDocument<T>(path, Encoding.UTF8.GetBytes($"{tag}\n{json}"), changed);
        return (value, false, false, changed);
    }

    private void StoreCachedDocument<T>(string path, byte[]? contents, bool changed)
    {
        lock (_mediaGate)
        {
            if (contents is not null)
                AtomicFile.Write(path, contents);
            else
            {
                try { File.Delete(path); }
                catch (DirectoryNotFoundException) { }
            }
            if (changed && typeof(T) == typeof(NesGamePage))
                _retainedArtwork = null;
        }
    }

    private string DocumentsPath => Path.Combine(_cacheDirectory, DocumentsDirectory);

    private string DocumentCachePath(Uri uri) => Path.Combine(DocumentsPath, CacheKey(uri) + ".cache");

    private T? GetCachedDocument<T>(string route) where T : class
    {
        using var cache = OpenCachedDocument(DocumentCachePath(new Uri(_origin, route)));
        ReadCachedTag(cache);
        return ReadCachedDocument<T>(cache);
    }

    private StreamReader? OpenCachedDocument(string path)
    {
        try
        {
            // Read the entry and close the file so a refresh can replace it, which Windows refuses while it is open.
            return new StreamReader(new MemoryStream(File.ReadAllBytes(path), writable: false));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            WarnAboutCache(UnreadableDocumentWarning, "Arcadary could not read a cached catalog document.");
            return null;
        }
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

    private T? ReadCachedDocument<T>(StreamReader? cache) where T : class
    {
        if (cache is null)
            return null;
        try { return JsonSerializer.Deserialize<T>(cache.ReadToEnd(), DocumentJson); }
        catch (IOException)
        {
            WarnAboutCache(UnreadableDocumentWarning, "Arcadary could not read a cached catalog document.");
        }
        catch (JsonException)
        {
            WarnAboutCache(InvalidDocumentWarning, "Arcadary ignored a malformed cached catalog document.");
        }
        return null;
    }

    private void WarnAboutCache(int warning, string message)
    {
        if ((Interlocked.Or(ref _cacheWarnings, warning) & warning) == 0)
            Trace.TraceWarning(message);
    }

    private (T? Value, bool IsCached, bool NotFound, bool Changed) ReadOfflineDocument<T>(
        StreamReader? cache, Func<T, bool> matches) where T : class
    {
        var value = ReadCachedDocument<T>(cache);
        return value is not null && matches(value) ? (value, true, false, false) : (null, false, false, false);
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
        Stream responseStream;
        try { responseStream = await content.ReadAsStreamAsync(readToken).ConfigureAwait(false); }
        catch (IOException ex) { throw new HttpRequestException("Could not open the catalog response stream.", ex); }
        using var source = responseStream;
        var buffer = new byte[64 * 1024];
        while (true)
        {
            inactivity?.CancelAfter(readTimeout);
            int count;
            try { count = await source.ReadAsync(buffer, readToken).ConfigureAwait(false); }
            catch (IOException ex) { throw new HttpRequestException("Could not read the catalog response stream.", ex); }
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

    internal sealed class MediaLease(NesCatalog catalog, string path) : IDisposable
    {
        private NesCatalog? _catalog = catalog;
        internal string Path { get; } = path;

        internal string ReleasePath()
        {
            Release(trim: false);
            return Path;
        }

        public void Dispose() => Release(trim: true);

        private void Release(bool trim) => Interlocked.Exchange(ref _catalog, null)?.ReleaseMedia(Path, trim);
    }
}
