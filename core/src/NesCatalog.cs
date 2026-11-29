using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Arcadary.Core;

public sealed record NesCatalogMatch(string GameId, string Title, string ReleaseId);

internal sealed class NesCatalog : IDisposable
{
    private readonly Uri _origin;
    private readonly HttpClient _http;
    private readonly Dictionary<Uri, CacheEntry> _cache = new();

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

    internal async Task<IReadOnlyList<NesCatalogMatch>> FindAsync(string sha1, CancellationToken consent, CancellationToken cancellationToken)
    {
        consent.ThrowIfCancellationRequested();
        cancellationToken.ThrowIfCancellationRequested();
        var lookup = new Uri(_origin, $"/v1/lookup/{sha1}.json");
        using var first = await _http.GetAsync(lookup, cancellationToken).ConfigureAwait(false);
        if (first.StatusCode == HttpStatusCode.NotFound)
            return [];
        if (first.StatusCode != HttpStatusCode.MovedPermanently || first.Headers.Location is not { } location)
        {
            first.EnsureSuccessStatusCode();
            throw new InvalidDataException("Unexpected catalog lookup response.");
        }

        var target = new Uri(lookup, location);
        var path = target.AbsolutePath.Split('/');
        if (target.GetLeftPart(UriPartial.Authority) != lookup.GetLeftPart(UriPartial.Authority) ||
            target.UserInfo.Length != 0 || target.Query.Length != 0 || target.Fragment.Length != 0 ||
            path is not ["", "v1", "releases" or "media", var file] || !file.EndsWith(".json", StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected catalog lookup redirect.");

        try { NesCore.ValidateSha1(file[..^5]); }
        catch (ArgumentException ex) { throw new InvalidDataException("Unexpected catalog resource checksum.", ex); }

        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        _cache.TryGetValue(target, out var cached);
        if (cached is not null)
            request.Headers.IfNoneMatch.Add(cached.ETag);

        consent.ThrowIfCancellationRequested();
        cancellationToken.ThrowIfCancellationRequested();
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotModified)
            return cached?.Matches ?? throw new InvalidDataException("Catalog returned 304 without a cached response.");
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            _cache.Remove(target);
            return [];
        }

        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        IReadOnlyList<NesCatalogMatch> matches = path[2] == "media"
            ? Array.AsReadOnly(json.RootElement.GetProperty("releases").EnumerateArray().Select(ReadMatch).OfType<NesCatalogMatch>().ToArray())
            : ReadMatch(json.RootElement) is { } match ? [match] : [];
        if (response.Headers.ETag is { } tag)
            _cache[target] = new CacheEntry(tag, matches);
        else
            _cache.Remove(target);
        return matches;
    }

    private static NesCatalogMatch? ReadMatch(JsonElement item)
    {
        var release = item.GetProperty("release");
        if (release.GetProperty("system").GetString() is not "nes")
            return null;
        var game = item.GetProperty("game");
        return new NesCatalogMatch(Required(game, "id"), Required(game, "title"), Required(release, "id"));
    }

    private static string Required(JsonElement item, string property) => item.GetProperty(property).GetString()
        ?? throw new InvalidDataException($"Catalog resource lacks {property}.");

    public void Dispose() => _http.Dispose();

    private sealed record CacheEntry(EntityTagHeaderValue ETag, IReadOnlyList<NesCatalogMatch> Matches);
}
