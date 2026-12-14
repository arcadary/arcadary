namespace Arcadary.Core;

public sealed class AmigaFirmwareException : EmulatorLoadException
{
    internal AmigaFirmwareException(string message, Exception? inner = null) : base(message, inner) { }
}

internal static class AmigaDisk
{
    internal const int Bytes = 80 * 2 * 11 * 512;
    internal sealed record LaunchProfile(string Model, string VideoStandard, string RomFileName, string Requirement);

    // Catalog release `kickstart` values, kept identical to the service's Release::KICKSTARTS.
    internal const string A500Kickstart13Id = "a500-1.3";
    internal const string A500PlusKickstart204Id = "a500plus-2.04";
    internal const string A1200Kickstart31Id = "a1200-3.1";

    // PUAE model names and the ROM file names it looks for in its system folder.
    private static readonly LaunchProfile A500Kickstart13 =
        new("A500", "PAL", AmigaFirmware.A500BootRom, "A500 Kickstart 1.3 (rev 34.005)");
    private static readonly LaunchProfile A500PlusKickstart204 =
        new("A500PLUS", "PAL", "kick37175.A500", "A500+ Kickstart 2.04 (rev 37.175)");
    private static readonly LaunchProfile A1200Kickstart31 =
        new("A1200OG", "PAL", "kick40068.A1200", "A1200 Kickstart 3.1 (rev 40.068)");

    internal static LaunchProfile ProfileFor(string? kickstart) => kickstart switch
    {
        null or A500Kickstart13Id => A500Kickstart13,
        A500PlusKickstart204Id => A500PlusKickstart204,
        A1200Kickstart31Id => A1200Kickstart31,
        _ => throw new AmigaFirmwareException("This release requires a different Amiga Kickstart profile. Update the launcher to play it."),
    };

    internal static (string Key, string Value)[] CoreOptions(LaunchProfile profile) =>
    [
        ("puae_model", profile.Model),
        ("puae_kickstart", profile.RomFileName),
        ("puae_video_standard", profile.VideoStandard),
        ("puae_video_resolution", "lores"),
        ("puae_floppy_multidrive", "disabled"),
        ("puae_floppy_write_protection", "disabled"),
        ("puae_floppy_write_redirect", "disabled"),
        ("puae_use_whdload", "disabled"),
        ("puae_use_boot_hd", "disabled"),
        ("puae_mapper_r3", "TOGGLE_VKBD"),
        ("puae_mapper_select", "---"),
    ];

    internal static void Validate(long length)
    {
        if (length != Bytes)
            throw new InvalidDataException("Expected a complete 880 KiB Amiga ADF disk image.");
    }

    internal static void StageKickstart(string coreSaveDirectory, string workingDirectory, LaunchProfile profile)
    {
        string path = KickstartPath(coreSaveDirectory, profile.RomFileName);
        byte[] image;
        try
        {
            using var file = File.OpenRead(path);
            long length = file.Length;
            if (!AmigaFirmware.IsRomSize(length))
                throw InvalidKickstart(profile);
            image = new byte[(int)length];
            file.ReadExactly(image);
            if (file.ReadByte() != -1 || AmigaFirmware.Identify(image)?.FileName != profile.RomFileName)
                throw InvalidKickstart(profile);
        }
        catch (EndOfStreamException error)
        {
            throw InvalidKickstart(profile, error);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new AmigaFirmwareException(
                $"The {profile.Requirement} ROM is missing. Upload it through Add games.", error);
        }
        string destination = Directory.CreateDirectory(Path.Combine(workingDirectory, "system")).FullName;
        File.WriteAllBytes(Path.Combine(destination, profile.RomFileName), image);
    }

    internal static void InstallFirmware(string coreSaveDirectory, IReadOnlyList<AmigaFirmware.Upload> uploads)
    {
        var destinations = uploads.Select(upload => KickstartPath(coreSaveDirectory, upload.Rom.FileName)).ToArray();
        for (int i = 0; i < uploads.Count; i++)
            AtomicFile.Write(destinations[i], uploads[i].Image.Span);
    }

    private static string KickstartPath(string coreSaveDirectory, string fileName)
    {
        string systemDirectory = Path.Combine(coreSaveDirectory, "system");
        string path = Path.Combine(systemDirectory, fileName);
        NesCore.RejectLink(Path.GetDirectoryName(coreSaveDirectory)!);
        NesCore.RejectLink(coreSaveDirectory);
        NesCore.RejectLink(systemDirectory);
        NesCore.RejectLink(path);
        return path;
    }

    private static AmigaFirmwareException InvalidKickstart(LaunchProfile profile, Exception? inner = null) =>
        new($"The Amiga Kickstart ROM is invalid. Upload an unencrypted {profile.Requirement} ROM through Add games.", inner);
}
