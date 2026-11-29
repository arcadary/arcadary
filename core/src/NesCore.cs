using System.Text;
using System.Text.Json;

namespace Arcadary.Core;

public sealed record NesIdentity(string FileSha1, string CatalogSha1);
public sealed record NesLibraryGame(string FileSha1, string Title);

public sealed class NesCore : IDisposable
{
    private const int MaxRomBytes = 16 * 1024 * 1024;
    private readonly string _data;
    private readonly NesCatalog _catalog;
    private readonly SemaphoreSlim _catalogGate = new(1);

    public NesCore(string appDataDirectory, Uri? service = null, HttpMessageHandler? transport = null)
    {
        _data = Path.GetFullPath(appDataDirectory);
        _catalog = new NesCatalog(service ?? new Uri("https://api.arcadary.org/"), transport);
    }

    public static NesIdentity Identify(ReadOnlySpan<byte> rom)
    {
        if (rom.Length < 16 || rom.Length > MaxRomBytes || !rom.StartsWith("NES\u001a"u8))
            throw new InvalidDataException("Expected an iNES or NES 2.0 cartridge image.");

        bool nes2 = (rom[7] & 0x0c) == 8;
        int prgHigh = nes2 ? rom[9] & 15 : 0;
        int chrHigh = nes2 ? rom[9] >> 4 : 0;
        ulong prgSize = RomSize(rom[4], prgHigh, 16 * 1024);
        ulong chrSize = RomSize(rom[5], chrHigh, 8 * 1024);
        int start = (rom[6] & 4) != 0 ? 528 : 16;
        // Check separately so even a bogus NES 2.0 exponent cannot overflow a sum.
        if (prgSize == 0 || rom.Length < start || prgSize > (ulong)(rom.Length - start) ||
            chrSize > (ulong)(rom.Length - start) - prgSize)
            throw new InvalidDataException("The NES cartridge image is truncated or has an invalid size.");

        return new NesIdentity(GameChecksum.Sha1(rom), GameChecksum.Sha1(rom[16..]));
    }

    private static ulong RomSize(byte low, int high, int unit)
    {
        if (high != 15)
            return (ulong)((high << 8) | low) * (ulong)unit;
        int exponent = low >> 2;
        return exponent > 24 ? MaxRomBytes + 1UL : (1UL << exponent) * (ulong)((low & 3) * 2 + 1);
    }

    public NesIdentity Import(Stream source, string? fileName = null)
    {
        using var bytes = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        int count;
        while ((count = source.Read(buffer)) != 0)
        {
            if (bytes.Length + count > MaxRomBytes)
                throw new InvalidDataException("The NES cartridge image exceeds the size limit.");
            bytes.Write(buffer, 0, count);
        }

        var rom = bytes.GetBuffer().AsSpan(0, (int)bytes.Length);
        var identity = Identify(rom);
        string path = GamePath(identity.FileSha1);
        AtomicFile.Write(path, rom, overwrite: false);
        if (fileName is not null)
        {
            string name = Path.GetFileNameWithoutExtension(fileName.Replace('\\', '/'));
            string title = new string(name.Where(c => !char.IsControl(c)).Take(120).ToArray()).Trim();
            if (title.Length > 0)
                AtomicFile.Write(path + ".title", Encoding.UTF8.GetBytes(title), overwrite: false);
        }
        return identity;
    }

    public IReadOnlyList<NesLibraryGame> ListGames()
    {
        if (!Directory.Exists(LibraryDirectory))
            return [];

        return Directory.EnumerateFiles(LibraryDirectory, "*.nes")
            .Select(path => (Path: path, Sha1: Path.GetFileNameWithoutExtension(path)))
            .Where(game => IsSha1(game.Sha1))
            .Select(game => new NesLibraryGame(game.Sha1, ReadTitle(game.Path) ?? game.Sha1))
            .OrderBy(game => game.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(game => game.FileSha1, StringComparer.Ordinal)
            .ToArray();
    }

    private static string? ReadTitle(string path)
    {
        try { return File.ReadAllText(path + ".title"); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public NesSession Start(string mesenLibrary, string fileSha1)
    {
        string path = GamePath(fileSha1);
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxRomBytes)
            throw new InvalidDataException("The NES cartridge image exceeds the size limit.");
        byte[] rom = new byte[stream.Length];
        stream.ReadExactly(rom);
        if (Identify(rom).FileSha1 != fileSha1 || stream.ReadByte() != -1)
            throw new InvalidDataException("The stored cartridge does not match its library checksum.");
        return new NesSession(mesenLibrary, path, Path.Combine(_data, "saves", fileSha1));
    }

    /// <summary>Null until the player has answered whether to use the catalog.</summary>
    public bool? CatalogConsent
    {
        get
        {
            try
            {
                return JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(SettingsPath))?.CatalogConsent;
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (JsonException) { return null; }
        }
    }

    public async Task SetCatalogConsentAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        await _catalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AtomicFile.Write(SettingsPath, JsonSerializer.SerializeToUtf8Bytes(new Settings(enabled)));
        }
        finally { _catalogGate.Release(); }
    }

    public async Task<IReadOnlyList<NesCatalogMatch>> LookupAsync(NesIdentity identity, CancellationToken cancellationToken = default)
    {
        await _catalogGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (CatalogConsent is not true)
                return [];
            // Some catalog entries know the exact image. Older NES DAT entries hash the body.
            var matches = await _catalog.FindAsync(ValidateSha1(identity.FileSha1), cancellationToken).ConfigureAwait(false);
            return matches.Count != 0 || identity.FileSha1 == identity.CatalogSha1 ? matches
                : await _catalog.FindAsync(ValidateSha1(identity.CatalogSha1), cancellationToken).ConfigureAwait(false);
        }
        finally { _catalogGate.Release(); }
    }

    private string SettingsPath => Path.Combine(_data, "settings.json");
    private string LibraryDirectory => Path.Combine(_data, "library");
    private string GamePath(string sha1) => Path.Combine(LibraryDirectory, ValidateSha1(sha1) + ".nes");

    private static bool IsSha1(string value) => value.Length == 40 &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static string ValidateSha1(string sha1)
    {
        if (!IsSha1(sha1))
            throw new ArgumentException("Expected a lowercase SHA-1 checksum.", nameof(sha1));
        return sha1;
    }

    public void Dispose()
    {
        _catalog.Dispose();
        _catalogGate.Dispose();
    }

    private sealed record Settings(bool? CatalogConsent);
}
