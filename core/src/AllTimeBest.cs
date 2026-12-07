using System.Text.Json;

namespace Arcadary.Core;

public sealed record BestSystemChip(string System, bool Owned);
public sealed record BestListRow(RankedGame Entry, bool Owned, IReadOnlyList<BestSystemChip> Chips)
{
    // Chips already have display order, so ties stay alphabetic within each preference.
    public IEnumerable<BestSystemChip> PreferredChips(string? selected) => Chips
        .OrderByDescending(chip => chip.System == selected)
        .ThenByDescending(chip => chip.Owned)
        .ThenByDescending(chip => chip.System == Entry.Systems[0])
        .ThenByDescending(chip => GameSystems.IsSupported(chip.System));
}

public sealed record BestListView(IReadOnlyList<BestListRow> Rows, int Owned, int Total, string Counter);

public static class AllTimeBest
{
    private sealed record CatalogSnapshot(Dictionary<string, string?> Systems, Dictionary<string, string[]> AdditionalGameSystems);
    private static readonly CatalogSnapshot Catalog = LoadCatalog();

    private static CatalogSnapshot LoadCatalog()
    {
        using var stream = typeof(AllTimeBest).Assembly.GetManifestResourceStream("Arcadary.RankedCatalogSystems.json")
            ?? throw new InvalidDataException("The ranked catalog systems snapshot is missing.");
        return JsonSerializer.Deserialize<CatalogSnapshot>(stream) ?? throw new InvalidDataException("Empty catalog snapshot.");
    }

    public static IReadOnlyList<string> Systems { get; } = InDisplayOrder(AllTimeRanking.Entries
        .SelectMany(entry => entry.Systems).Union(Catalog.Systems.Keys)).ToArray();

    private static IOrderedEnumerable<string> InDisplayOrder(IEnumerable<string> systems) =>
        systems.OrderBy(Label, StringComparer.OrdinalIgnoreCase).ThenBy(system => system, StringComparer.Ordinal);

    public static string Label(string system) => Catalog.Systems.GetValueOrDefault(system) ?? system switch
    {
        "3do" => "3DO",
        "amiga" => "Amiga",
        "amstradcpc" => "Amstrad CPC",
        "appleii" => "Apple II",
        "appleiigs" => "Apple IIGS",
        "arcade" => "Arcade",
        "atari5200" => "Atari 5200",
        "atari8bit" => "Atari 8-bit",
        "atarist" => "Atari ST",
        "bbcmicro" => "BBC Micro",
        "c64" => "Commodore 64",
        "cdi" => "Philips CD-i",
        "coco" => "TRS-80 Color Computer",
        "colecovision" => "ColecoVision",
        "dragon32" => "Dragon 32",
        "dreamcast" => "Dreamcast",
        "electron" => "Acorn Electron",
        "elektronika60" => "Elektronika 60",
        "fds" => "Famicom Disk System",
        "fm7" => "FM-7",
        "fmtowns" => "FM Towns",
        "gamecube" => "GameCube",
        "gamegear" => "Game Gear",
        "gb" => "Game Boy",
        "gba" => "Game Boy Advance",
        "gbc" => "Game Boy Color",
        "intellivision" => "Intellivision",
        "jaguar" => "Atari Jaguar",
        "jaguarcd" => "Atari Jaguar CD",
        "linux" => "Linux",
        "lynx" => "Atari Lynx",
        "mac" => "Macintosh",
        "mastersystem" => "Master System",
        "megadrive" => "Mega Drive / Genesis",
        "neogeo" => "Neo Geo",
        "neogeocd" => "Neo Geo CD",
        "ngpc" => "Neo Geo Pocket Color",
        "odyssey2" => "Odyssey²",
        "pc88" => "PC-88",
        "pc98" => "PC-98",
        "pcengine" => "PC Engine / TurboGrafx-16",
        "pcfx" => "PC-FX",
        "pdp1" => "PDP-1",
        "pdp10" => "PDP-10",
        "ps1" => "PlayStation",
        "ps2" => "PlayStation 2",
        "saturn" => "Sega Saturn",
        "sega32x" => "Sega 32X",
        "segacd" => "Sega CD",
        "sg1000" => "SG-1000",
        "supergrafx" => "SuperGrafx",
        "trs80" => "TRS-80",
        "unix" => "Unix",
        "vectrex" => "Vectrex",
        "wonderswan" => "WonderSwan",
        "wonderswancolor" => "WonderSwan Color",
        "x1" => "Sharp X1",
        "x68000" => "Sharp X68000",
        "xbox" => "Xbox",
        "zxspectrum" => "ZX Spectrum",
        _ => system.ToUpperInvariant()
    };

    public static string ChipLabel(string system) => system switch
    {
        "gb" => "GB", "gbc" => "GBC", "gba" => "GBA", "n64" => "N64", "c64" => "C64",
        "ps1" => "PS1", "ps2" => "PS2", "atari2600" => "2600", "atari5200" => "5200", "atari7800" => "7800",
        "amstradcpc" => "CPC", "coco" => "CoCo", "gamegear" => "GG", "fds" => "FDS",
        "megadrive" => "MD", "pcengine" => "PCE", "ngpc" => "NGPC", "cdi" => "CD-i",
        _ => Label(system)
    };

    public static IReadOnlyDictionary<string, IReadOnlySet<string>> OwnedSystems(IEnumerable<NesGameDetails> library) =>
        library.Where(game => game.GameId is not null).GroupBy(game => game.GameId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (IReadOnlySet<string>)group
                .SelectMany(NesCore.OwnedFiles).Select(file => file.System.Key()).ToHashSet(), StringComparer.Ordinal);

    public static BestListView Build(IReadOnlyList<RankedGame> entries,
        IReadOnlyDictionary<string, IReadOnlySet<string>> owned, string? system, bool ownedOnly)
    {
        var chipsByGame = entries.GroupBy(entry => entry.Game).ToDictionary(group => group.Key, group =>
        {
            var ownedOn = owned.GetValueOrDefault(group.Key);
            var systems = group.SelectMany(entry => entry.Systems)
                .Union(Catalog.AdditionalGameSystems.GetValueOrDefault(group.Key) ?? [])
                .Union(ownedOn?.AsEnumerable() ?? []);
            return InDisplayOrder(systems).Select(id => new BestSystemChip(id, ownedOn?.Contains(id) == true)).ToArray();
        });
        var rows = new List<BestListRow>();
        int total = 0, ownedCount = 0;
        foreach (var entry in entries)
        {
            var chips = chipsByGame[entry.Game];
            if (system is not null && !chips.Any(chip => chip.System == system))
                continue;
            bool inLibrary = owned.TryGetValue(entry.Game, out var ownedOn) && ownedOn.Count > 0;
            bool counts = inLibrary && (system is null || ownedOn!.Contains(system));
            total++;
            if (counts)
                ownedCount++;
            if (!ownedOnly || counts)
                rows.Add(new(entry, inLibrary, chips));
        }
        string label = system is null ? "" : $"{Label(system)} ";
        return new(rows, ownedCount, total, $"You have {ownedCount} of {total} {label}games");
    }
}
