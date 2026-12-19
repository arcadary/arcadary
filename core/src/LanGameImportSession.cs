using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Arcadary.Core;

public enum GameImportStatus { Added, AlreadyInLibrary, NotSupported }

public sealed record GameImportResult(string Title, GameImportStatus Status, string Detail, string? FileSha1 = null);

/// <summary>A paired library session available only on this device's local network.</summary>
public sealed partial class LanGameImportSession : IDisposable
{
    private const int PairingAttempts = 5;
    private const int Port = 8080;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpListener _listener;
    private readonly NesCore _core;
    private readonly bool _steamDeck;
    private readonly int _port;
    private readonly LocalNetwork[] _networks;
    private readonly string[] _names;
    private readonly ConcurrentQueue<GameImportResult> _results = new();
    private readonly HashSet<string> _tokens = new(StringComparer.Ordinal);
    private readonly byte[] _codeBytes;
    private readonly CancellationTokenSource _closed = new();
    private readonly object _pairing = new();
    private int _wrongCodes;
    private bool _pairingOpen;
    private int _pairingCount;
    private int _connectedCount;
    private long _pairingRequestedUntil;
    private int _disposed;

    public string Code { get; }
    public Task<Uri> Address { get; }
    public int PairingCount => Volatile.Read(ref _pairingCount);
    public bool IsPaired => Volatile.Read(ref _connectedCount) != 0;
    public bool IsPairingLocked { get { lock (_pairing) return _wrongCodes >= PairingAttempts; } }

    private LanGameImportSession(NesCore core, bool steamDeck, int port, HttpListener listener, LocalNetwork[] networks, bool pairingOpen)
    {
        _core = core;
        _steamDeck = steamDeck;
        _port = port;
        _networks = networks;
        _listener = listener;
        _pairingOpen = pairingOpen;
        string host = Dns.GetHostName();
        string shortName = host.Split('.', 2)[0];
        _names = [shortName, shortName + ".local"];
        Code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        _codeBytes = Encoding.ASCII.GetBytes(Code);
        Address = networks.Length == 0 ? Task.FromResult(new Uri($"http://127.0.0.1:{port}/"))
            : ResolveAddressAsync(_names, networks.Select(network => network.Address).ToArray(),
                LanHostnameLookup.ResolveAsync, _closed.Token);
        _ = ReceiveAsync(_closed.Token);
    }

    /// <summary>
    /// Windows and macOS players add games on the same computer. Serving only that computer needs no firewall
    /// or administrator approval. Steam devices serve the local network.
    /// </summary>
    public static bool ThisComputerOnly => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    public static LanGameImportSession Start(NesCore core, bool steamDeck, bool pairingOpen = true)
    {
        if (ThisComputerOnly)
            return StartLoopback(core, steamDeck, Port, pairingOpen);

        LocalNetwork[] networks = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
                adapter.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Select(adapter => adapter.GetIPProperties())
            .OrderByDescending(properties => properties.GatewayAddresses.Any(gateway =>
                gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))
            .SelectMany(properties => properties.UnicastAddresses)
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address))
            .Select(address => new LocalNetwork(address.Address, address.IPv4Mask))
            .ToArray();
        if (networks.Length == 0)
            throw new InvalidOperationException("Connect this device to a local network to add games.");

        return Start(core, steamDeck, Port, networks, pairingOpen, "*");
    }

    public static string StartupError(Exception error, bool windows)
    {
        if (error is InvalidOperationException)
            return "Connect to a local network with IPv4 and try again.";
        if (error is NetworkInformationException)
            return "Could not read the network adapters. Check your connection and try again.";

        // HttpListener reports a failed bind with the system's own code: 98 on Linux and 48 on macOS.
        int code = (error as HttpListenerException)?.NativeErrorCode ?? 0;
        if (windows ? code is 183 or 32 or 10048 : code is 98 or 48)
            return $"Port {Port} is in use. Close the other app using it and try again.";
        if (windows && code == 5)
            return $"Windows denied port {Port}. Another app may have reserved it. See the Launcher log.";
        if (!windows && code == 13)
            return $"Access to port {Port} was denied. Check network permissions.";
        return $"Could not start Add games on port {Port} (error {code}). See the Launcher log.";
    }

    // Keep the numeric address: Windows binds a "localhost" prefix to every network interface.
    internal static LanGameImportSession StartLoopback(NesCore core, bool steamDeck, int port, bool pairingOpen = true) =>
        Start(core, steamDeck, port, [], pairingOpen, "127.0.0.1");

    private static LanGameImportSession Start(NesCore core, bool steamDeck, int port, LocalNetwork[] networks, bool pairingOpen, string host)
    {
        var listener = new HttpListener { IgnoreWriteExceptions = true };
        listener.Prefixes.Add($"http://{host}:{port}/");
        try
        {
            listener.Start();
            return new LanGameImportSession(core, steamDeck, port, listener, networks, pairingOpen);
        }
        catch
        {
            listener.Close();
            throw;
        }
    }

    public void SetPairingOpen(bool open)
    {
        lock (_pairing)
        {
            _pairingOpen = open;
            _pairingRequestedUntil = 0;
        }
    }

    public bool TakePairingRequest()
    {
        lock (_pairing)
        {
            bool pending = _pairingRequestedUntil > Environment.TickCount64;
            _pairingRequestedUntil = 0;
            return pending;
        }
    }

    public bool TryReadResult(out GameImportResult result) => _results.TryDequeue(out result!);

    internal static async Task<Uri> ResolveAddressAsync(
        IReadOnlyList<string> names, IPAddress[] localAddresses,
        Func<string, CancellationToken, Task<IPAddress[]>> lookup, CancellationToken cancellationToken)
    {
        foreach (string name in names)
        {
            if (cancellationToken.IsCancellationRequested)
                break;
            if (Uri.CheckHostName(name) != UriHostNameType.Dns)
                continue;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            try
            {
                var resolved = await lookup(name, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                if (resolved.Length != 0 && resolved.All(localAddresses.Contains))
                    return new UriBuilder(Uri.UriSchemeHttp, name, Port).Uri;
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException) { }
        }
        return new UriBuilder(Uri.UriSchemeHttp, localAddresses[0].ToString(), Port).Uri;
    }

    private async Task ReceiveAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException) { return; }

            try
            {
                try { await HandleAsync(context, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
                catch (Exception)
                {
                    Trace.TraceWarning("The launcher could not complete a LAN request.");
                    await ReplyAsync(context.Response, 500, new { error = "The launcher could not complete that request." },
                        cancellationToken).ConfigureAwait(false);
                }
                context.Response.Close();
            }
            catch (Exception)
            {
                // A disconnected client or an already-started response can prevent an error reply.
                try { context.Response.Abort(); }
                catch (Exception) { }
            }
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var response = context.Response;
        response.KeepAlive = false;
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Content-Security-Policy"] =
            "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src blob:; connect-src 'self'; form-action 'none'; frame-ancestors 'none'; base-uri 'none'";

        if (!IsLocal(request))
        {
            response.StatusCode = 403;
            return;
        }
        if (request.HttpMethod == "GET" && request.RawUrl == "/")
        {
            await WriteAsync(response, 200, "text/html; charset=utf-8",
                LanGameImportPage.ForDevice(NesCore.DeviceName(_steamDeck)), cancellationToken).ConfigureAwait(false);
            return;
        }

        bool get = request.HttpMethod == "GET";
        bool post = request.HttpMethod == "POST";
        string? origin = request.Headers["Origin"];
        if ((!get && !post) || ((post || origin is not null) &&
            !string.Equals(origin, "http://" + request.Headers["Host"], StringComparison.OrdinalIgnoreCase)))
        {
            response.StatusCode = 403;
            return;
        }
        string? path = request.Url?.AbsolutePath;
        if (post && path == "/pair/request")
        {
            lock (_pairing)
            {
                if (!_pairingOpen)
                    _pairingRequestedUntil = Environment.TickCount64 + 120_000;
            }
            response.StatusCode = 204;
            return;
        }
        if (post && path == "/pair")
        {
            await PairAsync(context, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (request.Headers["X-Upload-Token"] is not { Length: 64 } token || !_tokens.Contains(token))
        {
            response.StatusCode = 403;
            return;
        }
        if (post && path == "/disconnect")
        {
            _tokens.Remove(token);
            Volatile.Write(ref _connectedCount, _tokens.Count);
            response.StatusCode = 204;
            return;
        }
        if (post && path == "/upload")
        {
            await UploadAsync(context, cancellationToken).ConfigureAwait(false);
            return;
        }
        await HandleLibraryAsync(context, path, cancellationToken).ConfigureAwait(false);
    }

    private bool IsLocal(HttpListenerRequest request)
    {
        if (request.Url is not { } url || request.RemoteEndPoint?.Address is not { } remote || url.Port != _port)
            return false;
        if (remote.IsIPv4MappedToIPv6)
            remote = remote.MapToIPv4();
        if (IPAddress.IsLoopback(remote) && (url.Host == "localhost" || url.Host == "127.0.0.1"))
            return true;
        if (!_networks.Any(network => network.Contains(remote)))
            return false;
        return _names.Contains(url.Host, StringComparer.OrdinalIgnoreCase) ||
            _networks.Any(network => network.Address.ToString() == url.Host);
    }

    private Task PairAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        string? code = context.Request.Headers["X-Pairing-Code"];
        int status;
        string? error;
        string? token = null;
        lock (_pairing)
        {
            if (!_pairingOpen)
                (status, error) = (403, "Check Arcadary for the pairing prompt, or open Add games.");
            else if (_wrongCodes >= PairingAttempts)
                (status, error) = (429, "Too many attempts. End the session and open a new one.");
            else if (code is null || code.Length != 6 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code), _codeBytes))
            {
                _wrongCodes++;
                (status, error) = (403, "The code did not match.");
            }
            else
            {
                token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                _tokens.Add(token);
                Volatile.Write(ref _connectedCount, _tokens.Count);
                Interlocked.Increment(ref _pairingCount);
                (status, error) = (200, null);
            }
        }
        return ReplyAsync(context.Response, status, error is null ? new { token } : new { error }, cancellationToken);
    }

    private async Task UploadAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var request = context.Request;
        var fileName = Path.GetFileName(request.QueryString["name"]?.Replace('\\', '/')) ?? string.Empty;
        if (fileName.Length is 0 or > 255 || fileName.Any(char.IsControl))
        {
            await ReplyAsync(context.Response, 400, new { error = "The game file has an invalid name." }, cancellationToken).ConfigureAwait(false);
            return;
        }

        GameImportResult result;
        IReadOnlyList<string> missingParts = [];
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        bool firmware = AmigaFirmware.IsExplicitExtension(extension);
        long length = request.ContentLength64;
        if (firmware && (extension == ".gz" ? length <= 0 || length > 2 * AmigaFirmware.MaximumRomBytes
            : !AmigaFirmware.IsRomSize(length)))
        {
            await ReplyAsync(context.Response, 400,
                new { error = "Choose a recognized, unencrypted Amiga Kickstart ROM or a ZIP or GZip containing one." },
                cancellationToken).ConfigureAwait(false);
            return;
        }
        int limit = extension == ".zip" ? NesCore.MaxArcadeZipBytes : NesCore.UploadLimitFor(extension);
        if (!firmware && (!GameSystems.GameFileExtensions.Contains(extension) || length <= 0 || length > limit))
        {
            string detail =
                extension is ".cue" or ".m3u" or ".gdi" or ".cdi" ? "Use a self-contained PlayStation or Dreamcast disc in CHD format." :
                "Not a supported game file";
            result = new GameImportResult(fileName, GameImportStatus.NotSupported, detail);
        }
        else
        {
            bool disc = extension == ".chd";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(disc ? TimeSpan.FromMinutes(15) : TimeSpan.FromSeconds(45));
            try
            {
                if (disc)
                    result = await _core.ImportOpticalDiscForBrowserAsync(request.InputStream, fileName,
                        request.ContentLength64, timeout.Token).ConfigureAwait(false);
                else
                {
                    using var content = new MemoryStream((int)request.ContentLength64);
                    Task copy = request.InputStream.CopyToAsync(content, timeout.Token);
                    try { await copy.WaitAsync(timeout.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException)
                    {
                        _ = copy.ContinueWith(fault => _ = fault.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        throw;
                    }
                    if (content.Length != request.ContentLength64)
                        throw new EndOfStreamException();

                    cancellationToken.ThrowIfCancellationRequested();
                    var image = content.GetBuffer().AsMemory(0, (int)content.Length);
                    // A ZIP is a Kickstart ROM, then a game for another system, then a known Arcade set.
                    // A reader that cannot use it leaves the reason for the reply in case none can.
                    Exception? refusal = null;
                    if (firmware || extension is ".bin" or ".zip")
                    {
                        List<AmigaFirmware.Upload> uploads = [];
                        try { uploads = AmigaFirmware.ReadUpload(image, extension); }
                        catch (Exception error) when (extension == ".zip" && error is AmigaFirmwareUploadException or InvalidDataException) { refusal = error; }
                        if (uploads.Count != 0)
                        {
                            firmware = true;
                            _core.ImportAmigaFirmware(uploads);
                            string installed = string.Join(", ", uploads.Select(upload => upload.Rom.Label).Distinct());
                            await ReplyAsync(context.Response, 200,
                                new { result = $"Installed {installed}", firmwareInstalled = true },
                                cancellationToken).ConfigureAwait(false);
                            return;
                        }
                    }
                    // Shared arcade chips are kept for every game that needs them, also when they arrive inside a game.
                    var parts = extension == ".zip" ? _core.ImportArcadeParts(content) : default;
                    GameImportResult? imported = null;
                    if (!parts.NothingElse)
                    {
                        try { imported = await _core.ImportForBrowserAsync(image, fileName, cancellationToken).ConfigureAwait(false); }
                        catch (InvalidDataException error) when (extension == ".zip") { refusal ??= error; }
                        if (extension == ".zip" && imported is null or { Status: GameImportStatus.NotSupported } &&
                            await _core.TryImportArcadeForBrowserAsync(content, fileName, timeout.Token).ConfigureAwait(false) is { } arcade)
                        {
                            imported = arcade;
                            missingParts = _core.MissingArcadeParts(arcade.Title, content);
                        }
                    }
                    if (parts.Zips is { Count: > 0 } && imported is null or { Status: GameImportStatus.NotSupported })
                    {
                        await ReplyAsync(context.Response, 200,
                            new { result = $"Installed shared arcade chips: {string.Join(", ", parts.Zips)}", firmwareInstalled = true },
                            cancellationToken).ConfigureAwait(false);
                        return;
                    }
                    if (imported is null)
                        ExceptionDispatchInfo.Throw(refusal!);
                    result = imported!;
                }
            }
            catch (AmigaFirmwareUploadException error)
            {
                await ReplyAsync(context.Response, 400, new { error = error.Message }, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (InvalidDataException error)
            {
                if (firmware)
                {
                    await ReplyAsync(context.Response, 400, new { error = error.Message }, cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }
                result = new GameImportResult(fileName, GameImportStatus.NotSupported,
                    disc || extension == GameSystems.CartridgeArchiveExtension || GameSystems.ForExtension(extension) is GameSystem.C64 or GameSystem.Amiga
                        ? error.Message : "Not a supported game file");
            }
            catch (EndOfStreamException)
            {
                await ReplyAsync(context.Response, 400, new { error = "The file did not arrive in full." },
                    cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (LibraryPathRedirectedException refusal)
            {
                await ReplyAsync(context.Response, 409, new { error = refusal.Message }, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when ((disc || extension == ".zip") && !cancellationToken.IsCancellationRequested)
            {
                await ReplyAsync(context.Response, 408, new { error = !disc ? "The ZIP upload timed out." : "The disc upload timed out." }, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                string saveError = firmware ? "The launcher could not save the Amiga Kickstart ROM."
                    : "The launcher could not save that game.";
                await ReplyAsync(context.Response, 500, new { error = saveError }, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
        }

        _results.Enqueue(result);
        string message = result.Status switch
        {
            GameImportStatus.Added => "Added",
            GameImportStatus.AlreadyInLibrary => "Already in your library",
            _ => result.Detail,
        };
        if (missingParts.Count != 0)
            message += $". {ArcadeParts.Missing(missingParts)}";
        await ReplyAsync(context.Response, 200, new { result = message, fileSha1 = result.FileSha1 }, cancellationToken).ConfigureAwait(false);
    }

    private static Task ReplyAsync(HttpListenerResponse response, int status, object value, CancellationToken cancellationToken) =>
        WriteAsync(response, status, "application/json; charset=utf-8", JsonSerializer.Serialize(value, Json), cancellationToken);

    private static async Task WriteAsync(HttpListenerResponse response, int status, string contentType, string value, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        response.StatusCode = status;
        response.ContentType = contentType;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _closed.Cancel();
        _listener.Close();
        _closed.Dispose();
    }

    private sealed record LocalNetwork(IPAddress Address, IPAddress Mask)
    {
        public bool Contains(IPAddress candidate)
        {
            if (candidate.AddressFamily != AddressFamily.InterNetwork)
                return false;
            var mask = Mask.GetAddressBytes();
            var own = Address.GetAddressBytes();
            var other = candidate.GetAddressBytes();
            return mask.Select((part, index) => (own[index] & part) == (other[index] & part)).All(equal => equal);
        }
    }
}
