using System.Security.Cryptography;

namespace Arcadary.Core;

public sealed class AmigaFirmwareException : EmulatorLoadException
{
    internal AmigaFirmwareException(string message, Exception? inner = null) : base(message, inner) { }
}

internal static class AmigaDisk
{
    internal const int Bytes = 80 * 2 * 11 * 512;
    internal const int KickstartBytes = 256 * 1024;
    internal const string KickstartRequirement = "A500 Kickstart 1.3 (rev 34.005)";
    private const string KickstartFile = "kick34005.A500";
    private const string KickstartMd5 = "82A21C1890CAE844B3DF741F2762D48D";

    internal static readonly (string Key, string Value)[] CoreOptions =
    [
        ("puae_model", "A500"),
        ("puae_kickstart", KickstartFile),
        ("puae_video_standard", "PAL"),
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

    internal static void StageKickstart(string coreSaveDirectory, string workingDirectory)
    {
        string path = KickstartPath(coreSaveDirectory);
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length != KickstartBytes)
                throw InvalidKickstart();
            byte[] image = new byte[KickstartBytes];
            file.ReadExactly(image);
            if (file.ReadByte() != -1 || !IsKickstart(image))
                throw InvalidKickstart();
            string destination = Directory.CreateDirectory(Path.Combine(workingDirectory, "system")).FullName;
            File.WriteAllBytes(Path.Combine(destination, KickstartFile), image);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new AmigaFirmwareException(
                $"The {KickstartRequirement} ROM is missing. Upload it through Add games.", error);
        }
    }

    internal static bool IsFirmwareExtension(string extension) => extension is ".rom" or ".a500";

    internal static void InstallKickstart(string coreSaveDirectory, ReadOnlySpan<byte> image)
    {
        if (!IsKickstart(image))
            throw new InvalidDataException($"Choose an unencrypted {KickstartRequirement} ROM.");
        AtomicFile.Write(KickstartPath(coreSaveDirectory), image);
    }

    private static bool IsKickstart(ReadOnlySpan<byte> image) =>
        image.Length == KickstartBytes && Convert.ToHexString(MD5.HashData(image)) == KickstartMd5;

    private static string KickstartPath(string coreSaveDirectory)
    {
        string systemDirectory = Path.Combine(coreSaveDirectory, "system");
        string path = Path.Combine(systemDirectory, KickstartFile);
        NesCore.RejectLink(Path.GetDirectoryName(coreSaveDirectory)!);
        NesCore.RejectLink(coreSaveDirectory);
        NesCore.RejectLink(systemDirectory);
        NesCore.RejectLink(path);
        return path;
    }

    private static AmigaFirmwareException InvalidKickstart() =>
        new($"The Amiga Kickstart ROM is invalid. Upload an unencrypted {KickstartRequirement} ROM through Add games.");
}
