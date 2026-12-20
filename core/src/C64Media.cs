using System.Buffers.Binary;

namespace Arcadary.Core;

public enum C64MediaType { Cartridge, Tape, FloppyDisk }

internal enum CrtHardware { Normal = 0, Ocean = 5, FunPlay = 7, SuperGames = 8, System3 = 15, Dinamic = 17, Zaxxon = 18, MagicDesk = 19, EasyFlash = 32 }

internal static class C64Media
{
    internal const int MaxBytes = 1024 * 1024;
    internal const int MaxTapBytes = 16 * 1024 * 1024;
    private const int MaxCartridgeBank = 127;
    private const int CrtChipHeaderSize = 16;
    internal const int MaxCartridgeBytes = MaxBytes + 64 + (MaxCartridgeBank + 1) * 2 * CrtChipHeaderSize;
    private const int NibHeaderSize = 256;
    private const int NibTrackSize = 8192;
    private const int FirstNibTrack = 2;
    private const int LastNibTrack = 84;
    internal const int MaxNibBytes = NibHeaderSize + (LastNibTrack - FirstNibTrack + 1) * NibTrackSize;
    private const int StandardDiskSize = 683 * 256;
    private const int TapeHeaderSize = 64;

    internal static bool IsDisk(string format) => format is ".d64" or ".g64" or ".nib";

    internal static C64MediaType? TypeFor(string format) => format switch
    {
        ".crt" => C64MediaType.Cartridge,
        ".tap" or ".t64" => C64MediaType.Tape,
        _ when IsDisk(format) => C64MediaType.FloppyDisk,
        _ => null,
    };

    internal static void Validate(ReadOnlySpan<byte> image, string format)
    {
        if (image.Length > format switch { ".tap" => MaxTapBytes, ".crt" => MaxCartridgeBytes, _ => MaxBytes })
            throw new InvalidDataException("This Commodore 64 image exceeds the size limit.");
        switch (format)
        {
            case ".crt": ValidateCartridge(image); break;
            case ".d64": ValidateDisk(image); break;
            case ".t64": ValidateTape(image); break;
            case ".g64": ValidateGcrDisk(image); break;
            case ".nib": ValidateNibDisk(image); break;
            case ".tap": ValidatePulseTape(image); break;
            default: throw new InvalidDataException("Unrecognized Commodore 64 file format.");
        }
    }

    internal static void ValidateWritableDisk(ReadOnlySpan<byte> image, string format)
    {
        if (format == ".g64")
            ValidateGcrDisk(image);
        else if (image.Length is not (StandardDiskSize or StandardDiskSize + 683))
            throw new InvalidDataException("Expected a 35-track Commodore 64 D64 image.");
    }

    private static void ValidateNibDisk(ReadOnlySpan<byte> image)
    {
        int dataLength = image.Length - NibHeaderSize;
        if (dataLength <= 0 || dataLength % NibTrackSize != 0 || image.Length > MaxNibBytes ||
            !image.StartsWith("MNIB-1541-RAW\u0001"u8))
            throw new InvalidDataException("Expected a version 1 Commodore 64 NIB disk with complete tracks.");

        int count = dataLength / NibTrackSize;
        Span<bool> seen = stackalloc bool[LastNibTrack + 1];
        seen.Clear();
        for (int i = 0; i < count; i++)
        {
            int track = image[16 + i * 2];
            if (track is < FirstNibTrack or > LastNibTrack || seen[track])
                throw new InvalidDataException("The NIB disk has an invalid or repeated track number.");
            seen[track] = true;
        }
        // VICE reads the descriptor pairs until it finds a zero track number.
        if (image[16 + count * 2] != 0)
            throw new InvalidDataException("The NIB track table has more entries than the disk image.");
    }

    private static void ValidateCartridge(ReadOnlySpan<byte> image)
    {
        if (image.Length < 64 || !image.StartsWith("C64 CARTRIDGE   "u8))
            throw new InvalidDataException("Expected a Commodore 64 CRT cartridge header.");
        uint header = BinaryPrimitives.ReadUInt32BigEndian(image[16..]);
        if (header < 64 || header >= image.Length || image[20] is not (1 or 2))
            throw new InvalidDataException("The CRT cartridge header is invalid.");

        var hardware = (CrtHardware)BinaryPrimitives.ReadUInt16BigEndian(image[22..]);
        var packets = image[(int)header..];
        if (hardware is CrtHardware.Ocean or CrtHardware.FunPlay or CrtHardware.SuperGames or CrtHardware.System3
            or CrtHardware.Dinamic or CrtHardware.MagicDesk or CrtHardware.EasyFlash)
        {
            ValidateBankedCartridge(packets, allowFlash: hardware == CrtHardware.EasyFlash);
            return;
        }
        ReadOnlySpan<(int Bank, int Address, int Size)> expected = (hardware, image[24], image[25]) switch
        {
            (CrtHardware.Normal, 0, 1) => [(0, 0x8000, 0x2000)],
            (CrtHardware.Normal, 0, 0) => [(0, 0x8000, 0x4000)],
            (CrtHardware.Zaxxon, _, _) => [(0, 0x8000, 0x1000), (0, 0xa000, 0x2000), (1, 0xa000, 0x2000)],
            _ => throw new InvalidDataException("This CRT cartridge type is unsupported."),
        };
        ValidateFixedCartridge(packets, expected);
    }

    private static void ValidateFixedCartridge(ReadOnlySpan<byte> packets, ReadOnlySpan<(int Bank, int Address, int Size)> expected)
    {
        int seen = 0;
        while (!packets.IsEmpty)
        {
            var chip = ReadChip(packets, allowFlash: false);
            int index = expected.IndexOf((chip.Bank, chip.Address, chip.Size));
            if (index < 0 || (seen & (1 << index)) != 0)
                throw new InvalidDataException("The CRT image has a truncated or unexpected ROM packet.");
            seen |= 1 << index;
            packets = packets[chip.Length..];
        }
        if (seen != (1 << expected.Length) - 1)
            throw new InvalidDataException("The CRT image is missing a ROM packet.");
    }

    private static void ValidateBankedCartridge(ReadOnlySpan<byte> packets, bool allowFlash)
    {
        var seen = new HashSet<(int Bank, int Address)>();
        while (!packets.IsEmpty)
        {
            var chip = ReadChip(packets, allowFlash);
            if (chip.Bank > MaxCartridgeBank || chip.Size is not (0x2000 or 0x4000) ||
                chip.Address is not (0x8000 or 0xa000 or 0xe000) || !seen.Add((chip.Bank, chip.Address)))
                throw new InvalidDataException("The CRT image has a truncated or unexpected ROM packet.");
            packets = packets[chip.Length..];
        }
        if (seen.Count == 0)
            throw new InvalidDataException("The CRT image is missing a ROM packet.");
    }

    private static (int Bank, int Address, int Size, int Length) ReadChip(ReadOnlySpan<byte> packet, bool allowFlash)
    {
        if (packet.Length < CrtChipHeaderSize || !packet.StartsWith("CHIP"u8))
            throw new InvalidDataException("The CRT image has an invalid ROM packet.");
        int type = BinaryPrimitives.ReadUInt16BigEndian(packet[8..]);
        if (type != 0 && !(allowFlash && type == 2))
            throw new InvalidDataException("The CRT image has an invalid ROM packet.");
        int size = BinaryPrimitives.ReadUInt16BigEndian(packet[14..]);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(packet[4..]);
        if (length != CrtChipHeaderSize + size || length > packet.Length)
            throw new InvalidDataException("The CRT image has a truncated or unexpected ROM packet.");
        return (BinaryPrimitives.ReadUInt16BigEndian(packet[10..]), BinaryPrimitives.ReadUInt16BigEndian(packet[12..]), size, (int)length);
    }

    private static void ValidateDisk(ReadOnlySpan<byte> image)
    {
        ValidateWritableDisk(image, ".d64");
        int bam = DiskOffset(18, 0);
        bool hasProgram = false;
        Span<bool> visited = stackalloc bool[683];
        visited.Clear();
        for (int track = image[bam], sector = image[bam + 1]; track != 0;)
        {
            int offset = VisitDiskSector(visited, track, sector);
            for (int entry = offset + 2; entry < offset + 256; entry += 32)
            {
                if (hasProgram || (image[entry] & 15) != 2)
                    continue;
                if ((image[entry] & 0x80) == 0 || image[entry + 1] == 0)
                    throw new InvalidDataException("The first D64 program is incomplete.");
                ValidateProgramChain(image, image[entry + 1], image[entry + 2]);
                hasProgram = true;
            }
            track = image[offset];
            sector = image[offset + 1];
        }
        if (!hasProgram)
            throw new InvalidDataException("There is no program to start on this D64 disk.");
    }

    private static void ValidateProgramChain(ReadOnlySpan<byte> image, int track, int sector)
    {
        Span<bool> visited = stackalloc bool[683];
        visited.Clear();
        while (track != 0)
        {
            int offset = VisitDiskSector(visited, track, sector);
            track = image[offset];
            sector = image[offset + 1];
        }
        if (sector == 0)
            throw new InvalidDataException("The D64 program has an invalid final sector.");
    }

    private static int VisitDiskSector(Span<bool> visited, int track, int sector)
    {
        int offset = DiskOffset(track, sector);
        if (offset < 0 || visited[offset / 256])
            throw new InvalidDataException("The D64 image has an invalid or circular sector chain.");
        visited[offset / 256] = true;
        return offset;
    }

    private static int DiskOffset(int track, int sector)
    {
        if (track is < 1 or > 35 || sector >= Sectors(track))
            return -1;
        int index = sector;
        for (int previous = 1; previous < track; previous++)
            index += Sectors(previous);
        return index * 256;
    }

    private static int Sectors(int track) => track <= 17 ? 21 : track <= 24 ? 19 : track <= 30 ? 18 : 17;

    private static void ValidateGcrDisk(ReadOnlySpan<byte> image)
    {
        if (image.Length < 12 || !image.StartsWith("GCR-1541"u8) || image[8] != 0 || image[9] is < 1 or > 84)
            throw new InvalidDataException("Expected a version 0 Commodore 64 G64 disk image.");
        int tracks = image[9], trackLimit = BinaryPrimitives.ReadUInt16LittleEndian(image[10..]);
        int header = 12 + tracks * 8;
        if (trackLimit == 0 || image.Length < header)
            throw new InvalidDataException("The G64 track table is invalid.");

        var regions = new List<(long Start, long End)>();
        var offsets = new HashSet<uint>();
        for (int i = 0; i < tracks; i++)
        {
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(image[(12 + i * 4)..]);
            uint speed = BinaryPrimitives.ReadUInt32LittleEndian(image[(12 + tracks * 4 + i * 4)..]);
            if (offset == 0)
                continue;
            if (offset < header || (long)offset + 2 + trackLimit > image.Length || !offsets.Add(offset))
                throw new InvalidDataException("A G64 track has no room for its full writable length.");
            int length = BinaryPrimitives.ReadUInt16LittleEndian(image[(int)offset..]);
            if (length == 0 || length > trackLimit)
                throw new InvalidDataException("A G64 track has an invalid length.");
            regions.Add((offset, (long)offset + 2 + trackLimit));
            if (speed > 3)
            {
                if (speed < header || (long)speed + (length + 3) / 4 > image.Length)
                    throw new InvalidDataException("A G64 track has an invalid speed map.");
                regions.Add((speed, (long)speed + (length + 3) / 4));
            }
        }
        if (offsets.Count == 0)
            throw new InvalidDataException("The G64 image contains no tracks.");
        long previous = header;
        foreach (var (start, end) in regions.Distinct().OrderBy(region => region.Start))
        {
            if (start < previous)
                throw new InvalidDataException("The G64 disk has overlapping tracks or speed maps.");
            previous = end;
        }
    }

    private static void ValidatePulseTape(ReadOnlySpan<byte> image)
    {
        const int header = 20;
        if (image.Length < header || !image.StartsWith("C64-TAPE-RAW"u8) || image[12] > 2 ||
            (image[12] == 2 && image[13] != 0))
            throw new InvalidDataException("Expected a Commodore 64 Datasette TAP image.");
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(image[16..]);
        if (length == 0 || length > image.Length - header)
            throw new InvalidDataException("The TAP image has missing or truncated pulses.");
        if (image[12] == 0)
            return;
        for (int position = header; position < header + length;)
        {
            position += image[position] == 0 ? 4 : 1;
            if (position > header + length)
                throw new InvalidDataException("The TAP image ends inside an extended pulse.");
        }
    }

    private static void ValidateTape(ReadOnlySpan<byte> image)
    {
        if (image.Length < TapeHeaderSize ||
            !(image.StartsWith("C64 tape image file"u8) || image.StartsWith("C64S tape file"u8) ||
              image.StartsWith("C64S tape image file"u8)))
            throw new InvalidDataException("Expected a Commodore 64 T64 program container.");

        int entries = Math.Max(1, (int)BinaryPrimitives.ReadUInt16LittleEndian(image[34..]));
        int used = Math.Max(1, (int)BinaryPrimitives.ReadUInt16LittleEndian(image[36..]));
        int dataStart = TapeHeaderSize + 32 * entries;
        if (entries > 1024 || used > entries || dataStart >= image.Length)
            throw new InvalidDataException("The T64 directory is invalid.");

        uint firstOffset = 0;
        ushort firstLoad = 0, firstEnd = 0;
        var offsets = new HashSet<uint>();
        for (int i = 0; i < used; i++)
        {
            var entry = image[(TapeHeaderSize + 32 * i)..];
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            if (entry[0] == 0)
                continue;
            if (offset < dataStart || offset >= image.Length || !offsets.Add(offset))
                throw new InvalidDataException("The T64 image has an invalid program offset.");
            if (entry[0] == 1 && firstOffset == 0)
            {
                firstOffset = offset;
                firstLoad = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
                firstEnd = BinaryPrimitives.ReadUInt16LittleEndian(entry[4..]);
            }
        }
        if (firstOffset == 0 || firstLoad != 0x0801)
            throw new InvalidDataException("The first T64 program must load at the start of BASIC.");

        int nextOffset = (int)offsets.Where(offset => offset > firstOffset).DefaultIfEmpty((uint)image.Length).Min();
        int available = nextOffset - (int)firstOffset;
        int declared = firstEnd - firstLoad;
        int size = declared > 0 ? Math.Min(declared, available) : available;
        int line = 0;
        var program = image.Slice((int)firstOffset, size);
        while (line + 1 < size)
        {
            ushort next = BinaryPrimitives.ReadUInt16LittleEndian(program[line..]);
            if (program[line + 1] == 0 && line > 0)
                return;
            int target = next - firstLoad;
            if (target <= line + 4 || target >= size || program[target - 1] != 0)
                break;
            line = target;
        }
        throw new InvalidDataException("The first T64 program has an invalid BASIC startup.");
    }
}
