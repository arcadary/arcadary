using System.Reflection;
using System.Text.Json;

namespace Arcadary.Core;

/// <summary>A shipped part with its licence. <see cref="Text"/> is null when its notice is not in the repository.</summary>
public sealed record LauncherLicence(string Name, string Version, string Licence, string? Text);

internal static class LauncherLicences
{
    private static readonly Assembly Assembly = typeof(LauncherLicences).Assembly;

    /// <summary>Parts shipped with Arcadary. The client supplies the engine's version and its own licence notice.</summary>
    internal static IReadOnlyList<LauncherLicence> Load(string engineVersion, string engineNotice)
    {
        using var stream = Assembly.GetManifestResourceStream("Arcadary.EmulatorCores.json")!;
        using var pins = JsonDocument.Parse(stream);
        var cores = pins.RootElement.GetProperty("cores");
        return
        [
            new("Arcadary", ApplicationVersion(), "GPL-3.0", Notice("LICENSE")),
            new("Arcade set index", "0.289", "GPL-2.0-or-later", Notice("arcade-index.txt")),
            new("Mesen NES emulator", CoreVersion(cores, "mesen", " (", ")"), "GPL-3.0-or-later", Notice("mesen-LICENSE.txt")),
            new("bsnes SNES emulator", CoreVersion(cores, "bsnes", "+"), "GPL-3.0-or-later, ISC, MIT",
                Notice("bsnes-LICENSE.txt") + "\n\n" + Notice("bsnes-GPLv3.txt") + "\n\n" + Notice("bsnes-SameBoy-LICENSE.txt")),
            new("SameBoy Game Boy emulator", CoreVersion(cores, "sameboy", "+"), "MIT/Expat", Notice("sameboy-LICENSE.txt")),
            new("Tia Atari 2600 emulator", CoreVersion(cores, "tia", "+"), "GPL-2.0-or-later",
                Notice("tia-NOTICE.txt") + "\n\n" + Notice("tia-COPYING.txt")),
            new("ProSystem Atari 7800 emulator", CoreVersion(cores, "prosystem", " "), "GPL-2.0-or-later",
                Notice("prosystem-NOTICE.txt") + "\n\n" + Notice("prosystem-LICENSE.txt") + "\n\n" +
                Notice("prosystem-CoreTone-LICENSE.txt")),
            new("BlastEm Mega Drive emulator", CoreVersion(cores, "blastem", " "), "GPL-3.0",
                Notice("blastem-NOTICE.txt") + "\n\n" + Notice("bsnes-GPLv3.txt")),
            new("Flycast Dreamcast emulator", CoreVersion(cores, "flycast", "+"), "GPL-2.0-or-later",
                Notice("flycast-LICENSE.txt") + "\n\n" + Notice("flycast-fonts.txt")),
            new("Godot Engine", engineVersion, "MIT", engineNotice),
            new(".NET runtime", Environment.Version.ToString(), "MIT", Notice("dotnet-LICENSE.txt") + "\n\n" + Notice("dotnet-ThirdPartyNotices.txt")),
            new("dav1d AV1 decoder", "1.5.5", "BSD-2-Clause", Notice("dav1d.txt")),
            new("Concentus Opus decoder", "2.2.3", "BSD-3-Clause", Notice("Concentus.txt")),
        ];
    }

    private static string CoreVersion(JsonElement cores, string name, string separator, string suffix = "")
    {
        var core = cores.GetProperty(name);
        string version = core.GetProperty("display_version").GetString()!;
        string revision = core.GetProperty("commit").GetString()!;
        return version + separator + revision[..7] + suffix;
    }

    private static string ApplicationVersion()
    {
        var version = Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(version))
            return "dev";

        // The SDK appends "+<commit sha>"; keep the short form.
        int metadata = version.IndexOf('+');
        int revisionStart = Math.Max(metadata, version.LastIndexOf('.')) + 1;
        string revision = version[revisionStart..];
        return metadata >= 0 && revision.Length is 40 or 64 && revision.All(char.IsAsciiHexDigit)
            ? version[..(revisionStart + 7)]
            : version;
    }

    private static string Notice(string name)
    {
        using var stream = Assembly.GetManifestResourceStream("Arcadary.Licences." + name)
            ?? throw new InvalidOperationException($"Licence notice {name} is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
