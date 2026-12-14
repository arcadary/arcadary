#nullable enable

using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class AmigaTests
{
    [Fact]
    public void A500WritesToThePrivateDiskAndReopensWithTheWrite()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_PUAE");
        string? rom = Environment.GetEnvironmentVariable("ARCADARY_TEST_KICKSTART13");
        Assert.SkipUnless(File.Exists(library) && File.Exists(rom),
            "Set ARCADARY_TEST_PUAE and ARCADARY_TEST_KICKSTART13 to a local core and A500 ROM.");

        var data = Directory.CreateTempSubdirectory("arcadary-amiga-");
        try
        {
            string system = Directory.CreateDirectory(Path.Combine(data.FullName, "saves", "puae", "system")).FullName;
            File.Copy(rom!, Path.Combine(system, "kick34005.A500"));
            using var core = new NesCore(data.FullName);
            byte[] image = DiskThatWritesASector();
            string sha1 = core.Import(new MemoryStream(image), "Write test.adf").FileSha1;
            string file = sha1 + ".adf";

            using (var session = core.Start(library!, sha1))
            {
                Assert.InRange(session.FramesPerSecond, 49.5, 50.5);
                for (int frame = 0; frame < 1000; frame++)
                    session.Step();

                byte[] gameFrame = session.Step().Rgba.ToArray();
                session.Step(NesButtons.Select);
                Assert.Equal(gameFrame, session.Step().Rgba.ToArray());

                session.Step(NesButtons.R3);
                Assert.False(gameFrame.AsSpan().SequenceEqual(session.Step().Rgba.Span));
                session.Step(NesButtons.R3);
                Assert.Equal(gameFrame, session.Step().Rgba.ToArray());
            }

            byte[] saved = File.ReadAllBytes(Path.Combine(data.FullName, "saves", file));
            Assert.Equal(image[512..1024], saved[1024..1536]);
            Assert.Equal(image, File.ReadAllBytes(Path.Combine(data.FullName, "library", file)));
            Assert.False(File.Exists(Path.Combine(data.FullName, "saves", sha1 + ".state")));

            using (core.Start(library!, sha1))
            {
                string workingFile = Directory.EnumerateFiles(Path.Combine(data.FullName, "cache", "sessions"),
                    file, SearchOption.AllDirectories).Single();
                Assert.Equal(saved, File.ReadAllBytes(workingFile));
            }
        }
        finally { data.Delete(recursive: true); }
    }

    private static byte[] DiskThatWritesASector()
    {
        var image = new byte[880 * 1024];
        "DOS\0"u8.CopyTo(image);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(8), 880);
        // Kickstart passes trackdisk's IORequest in A1 and ExecBase in A6.
        // Set io_Data to the boot block's second sector, length to 512 and offset to 1024.
        // Call DoIO with CMD_WRITE and again with CMD_UPDATE to flush the track.
        byte[] bootCode = Convert.FromHexString(
            "244941FA01F023480028237C000002000024237C00000400002C" +
            "337C0003001C4EAEFE38224A337C0004001C4EAEFE3860FE");
        bootCode.CopyTo(image, 12);
        image.AsSpan(512, 512).Fill(0x5a);

        uint checksum = 0;
        for (int offset = 0; offset < 1024; offset += 4)
        {
            uint word = BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(offset));
            uint sum = unchecked(checksum + word);
            checksum = sum < checksum ? sum + 1 : sum;
        }
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(4), ~checksum);
        return image;
    }
}
