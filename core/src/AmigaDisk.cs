using System.Security.Cryptography;

namespace Arcadary.Core;

internal static class AmigaDisk
{
    internal const int Bytes = 80 * 2 * 11 * 512;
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
        string systemDirectory = Path.Combine(coreSaveDirectory, "system");
        string path = Path.Combine(systemDirectory, KickstartFile);
        NesCore.RejectLink(coreSaveDirectory);
        NesCore.RejectLink(systemDirectory);
        NesCore.RejectLink(path);
        string instruction = $"Place an A500 Kickstart 1.3 ROM (rev 34.005) named {KickstartFile} in saves/puae/system.";
        try
        {
            using var file = File.OpenRead(path);
            byte[] image = new byte[256 * 1024];
            if (file.Length != image.Length)
                throw EmulatorLoadException.For(GameSystem.Amiga, instruction);
            file.ReadExactly(image);
            if (file.ReadByte() != -1 || Convert.ToHexString(MD5.HashData(image)) != KickstartMd5)
                throw EmulatorLoadException.For(GameSystem.Amiga, instruction);
            string destination = Directory.CreateDirectory(Path.Combine(workingDirectory, "system")).FullName;
            File.WriteAllBytes(Path.Combine(destination, KickstartFile), image);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw EmulatorLoadException.For(GameSystem.Amiga, instruction, error);
        }
    }
}
