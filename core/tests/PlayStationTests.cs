#nullable enable

using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class PlayStationTests
{
    [Fact]
    public void ReadsSoftwareFramesAndResumesWithTheOptionalSwanStationCore()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_SWANSTATION");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_SWANSTATION to the pinned SwanStation build.");
        var data = Directory.CreateTempSubdirectory("arcadary-ps1-core-");
        try
        {
            using var core = new NesCore(data.FullName);
            var identity = core.Import(new MemoryStream(DiscImage(bootable: true)), "Synthetic.chd");
            using (var session = core.Start(library!, identity.FileSha1))
            {
                Assert.False(session.HasResume());
                bool video = false;
                bool audio = false;
                for (int i = 0; i < 600; i++)
                {
                    var frame = session.Step();
                    video |= DisplaysTestPicture(frame);
                    audio |= !frame.StereoPcm.IsEmpty;
                    if (video && audio)
                        break;
                }
                Assert.True(video, "The original test executable did not display its solid red picture.");
                Assert.True(audio, "The core did not deliver audio frames.");
                session.SaveResume();
            }

            using var resumed = core.Start(library!, identity.FileSha1);
            Assert.True(resumed.TryResume());
            Assert.True(DisplaysTestPicture(resumed.Step()), "The saved picture did not return after resuming.");
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void DoesNotContinueToUseTheCatalogIdentityAfterTheDiscChanges()
    {
        var data = Directory.CreateTempSubdirectory("arcadary-ps1-identity-");
        try
        {
            using var core = new NesCore(data.FullName);
            var identity = core.Import(new MemoryStream(DiscImage()), "Synthetic.chd");
            string path = Path.Combine(data.FullName, "library", identity.FileSha1 + ".chd");
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write))
            {
                file.Position = file.Length - 1;
                file.WriteByte(1);
            }
            File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch);

            var refusal = Assert.Throws<InvalidDataException>(() => core.Start("missing-core", identity.FileSha1));
            Assert.Contains("library checksum", refusal.Message);
        }
        finally { data.Delete(recursive: true); }
    }

    private static bool DisplaysTestPicture(NesFrame frame)
    {
        var pixels = frame.Rgba.Span;
        if (pixels.IsEmpty)
            return false;
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i] < 230 || pixels[i + 1] > 15 || pixels[i + 2] > 15)
                return false;
        return true;
    }

    internal static byte[] DiscImage(bool bootable = false)
    {
        const int header = 124, frameBytes = 2448, sectors = 300, framesPerHunk = 4;
        const int hunkBytes = framesPerHunk * frameBytes, hunks = sectors / framesPerHunk;
        const int metadata = header + hunks * sizeof(uint);
        var tag = Encoding.ASCII.GetBytes("TRACK:1 TYPE:MODE2_RAW SUBTYPE:NONE FRAMES:300 PREGAP:0 PGTYPE:MODE1 PGSUB:NONE POSTGAP:0\0");
        var image = new byte[(hunks + 1) * hunkBytes];
        "MComprHD"u8.CopyTo(image);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(8), header);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(12), 5);
        BinaryPrimitives.WriteUInt64BigEndian(image.AsSpan(32), sectors * frameBytes);
        BinaryPrimitives.WriteUInt64BigEndian(image.AsSpan(40), header);
        BinaryPrimitives.WriteUInt64BigEndian(image.AsSpan(48), metadata);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(56), hunkBytes);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(60), frameBytes);
        for (int hunk = 0; hunk < hunks; hunk++)
            BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(header + hunk * sizeof(uint)), (uint)hunk + 1);
        "CHT2"u8.CopyTo(image.AsSpan(metadata));
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(metadata + 4), (uint)tag.Length);
        tag.CopyTo(image, metadata + 16);
        if (bootable)
            WriteBootVolume(image.AsSpan(hunkBytes), sectors, frameBytes);
        return image;
    }

    private static void WriteBootVolume(Span<byte> sectors, int sectorCount, int frameBytes)
    {
        const int payloadSize = 2048;
        const int rootSector = 20, executableSector = 21;
        Span<byte> Payload(int address, Span<byte> frames) => frames.Slice(address * frameBytes + 24, payloadSize);
        for (int address = 0; address < sectorCount; address++)
        {
            var sector = sectors.Slice(address * frameBytes, frameBytes);
            int time = address + 150;
            sector.Slice(1, 10).Fill(0xff);
            sector[12] = Bcd(time / (75 * 60));
            sector[13] = Bcd(time / 75 % 60);
            sector[14] = Bcd(time % 75);
            sector[15] = 2; // CD-ROM XA Mode 2 Form 1.
            sector[18] = sector[22] = 0x08; // Data submode, repeated in both XA subheaders.
        }

        var volume = Payload(16, sectors);
        volume[0] = 1;
        "CD001"u8.CopyTo(volume[1..]);
        volume[6] = 1;
        volume.Slice(8, 64).Fill((byte)' ');
        "ARCADARY_TEST"u8.CopyTo(volume[40..]);
        WriteIsoInt32(volume[80..], (uint)sectorCount);
        WriteIsoInt16(volume[120..], 1); // Volume set size.
        WriteIsoInt16(volume[124..], 1); // Volume sequence number.
        WriteIsoInt16(volume[128..], payloadSize);
        WriteIsoInt32(volume[132..], 10);
        BinaryPrimitives.WriteUInt32LittleEndian(volume[140..], 18);
        BinaryPrimitives.WriteUInt32BigEndian(volume[148..], 19);
        WriteDirectoryRecord(volume[156..], rootSector, payloadSize, [0], directory: true);
        volume[881] = 1;

        var terminator = Payload(17, sectors);
        terminator[0] = 255;
        "CD001"u8.CopyTo(terminator[1..]);
        terminator[6] = 1;
        var littlePath = Payload(18, sectors);
        var bigPath = Payload(19, sectors);
        littlePath[0] = bigPath[0] = 1; // Root identifier length.
        BinaryPrimitives.WriteUInt32LittleEndian(littlePath[2..], rootSector);
        BinaryPrimitives.WriteUInt32BigEndian(bigPath[2..], rootSector);
        BinaryPrimitives.WriteUInt16LittleEndian(littlePath[6..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(bigPath[6..], 1);

        var directory = Payload(rootSector, sectors);
        int offset = WriteDirectoryRecord(directory, rootSector, payloadSize, [0], directory: true);
        offset += WriteDirectoryRecord(directory[offset..], rootSector, payloadSize, [1], directory: true);
        // OpenBIOS boots PSX.EXE by default when the disc has no SYSTEM.CNF.
        WriteDirectoryRecord(directory[offset..], executableSector, 2 * payloadSize, "PSX.EXE;1"u8);

        var header = Payload(executableSector, sectors);
        "PS-X EXE"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x10..], 0x80010000); // Entry point.
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x18..], 0x80010000); // Load address.
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x1c..], payloadSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0x30..], 0x801fff00); // Stack address.
        WriteTestProgram(Payload(executableSector + 1, sectors));
    }

    private static int WriteDirectoryRecord(Span<byte> record, uint sector, uint size, ReadOnlySpan<byte> name, bool directory = false)
    {
        int length = (34 + name.Length) & ~1;
        record[0] = (byte)length;
        WriteIsoInt32(record[2..], sector);
        WriteIsoInt32(record[10..], size);
        record[18] = 126; // Years after 1900.
        record[19] = record[20] = 1;
        record[25] = directory ? (byte)2 : (byte)0;
        WriteIsoInt16(record[28..], 1);
        record[32] = (byte)name.Length;
        name.CopyTo(record[33..]);
        return length;
    }

    private static byte Bcd(int value) => (byte)(((value / 10) << 4) | (value % 10));

    private static void WriteIsoInt16(Span<byte> field, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(field, value);
        BinaryPrimitives.WriteUInt16BigEndian(field[2..], value);
    }

    private static void WriteIsoInt32(Span<byte> field, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(field, value);
        BinaryPrimitives.WriteUInt32BigEndian(field[4..], value);
    }

    private static void WriteTestProgram(Span<byte> program)
    {
        // Set the GPU registers for a 320 x 240 NTSC picture and fill it with red.
        uint[] instructions =
        [
            0x3c081f80,  // LUI t0, 0x1f80     (GPU ports at 0x1f801810 and 0x1f801814).
            0xad001814,  // SW zero, 0x1814(t0) (GP1 reset).
            0x3c090800, 0x35290001, 0xad091814, // GP1 display mode.
            0x3c0906c6, 0x35290260, 0xad091814, // GP1 horizontal range.
            0x3c090704, 0x35290010, 0xad091814, // GP1 vertical range.
            0x3c090500, 0xad091814,             // GP1 display origin.
            0x3c090200, 0x352900ff, 0xad091810, // GP0 rectangle fill, red.
            0xad001810,                         // Top-left corner.
            0x3c0900f0, 0x35290140, 0xad091810, // 320 x 240 size.
            0x3c090300, 0xad091814,             // GP1 enable display.
            0x1000ffff, 0,                      // Keep the frame visible.
        ];
        for (int i = 0; i < instructions.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(program[(i * 4)..], instructions[i]);
    }
}
