#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class N64Tests
{
    [Fact]
    public void ReleaseStickRoutingReadsNativeStateWithoutChangingIt()
    {
        var pad = new N64PadBindings(new Dictionary<string, string> {
            ["pad_sticks_when"] = "000000&ff=04,000001&fc=00", ["pad_swap_x"] = "always",
            ["pad_swap_y"] = "000001&01=01", ["pad_reverse_right_y"] = "000002&01=00"
        });
        var sticks = new GamepadAxes(10, 20, 30, 40);
        var ram = BitConverter.GetBytes(0x04000100u);
        Assert.Equal(new GamepadAxes(30, 20, 10, 40), pad.Sticks!.Resolve(ram).Apply(sticks));
        ram = BitConverter.GetBytes(0x04010000u);
        Assert.Equal(new GamepadAxes(30, -40, 10, 20), pad.Sticks.Resolve(ram).Apply(sticks));
        Assert.Equal(sticks, pad.Sticks.Resolve([]).Apply(sticks));
        Assert.Equal(sticks, pad.Sticks.Resolve(BitConverter.GetBytes(0x04040000u)).Apply(sticks));
        Assert.Null(N64PadBindings.Standard.Sticks);
    }

    [Fact]
    public void MarioKartHelpAndGameplayUseTheSameReleaseAssignments()
    {
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "mario-kart-64.json"));
        var game = JsonSerializer.Deserialize<NesGamePage>(json,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;
        var bindings = new N64PadBindings(Assert.Single(game.Releases!).InputOverrides);
        var actions = game.ControlsFor(GameSystem.N64)!.ToDictionary(row => row.Button!, row => row.Action);
        Assert.Equal(bindings.South, bindings.RightTrigger);
        Assert.Equal(bindings.West, bindings.East);
        Assert.Equal(bindings.East, bindings.LeftTrigger);
        Assert.Equal((NesButtons.B, "Accelerate"), (bindings.South.Input, actions[bindings.South.Key]));
        Assert.Equal((NesButtons.Y, "Back / brake"), (bindings.East.Input, actions[bindings.East.Key]));
        Assert.Equal((NesButtons.L2, "Use item"), (bindings.North.Input, actions[bindings.North.Key]));
        Assert.Equal((NesButtons.R, "Hop / drift"), (bindings.RightBumper.Input, actions[bindings.RightBumper.Key]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingOrUnknownAssignmentsKeepTheOriginalLayout(bool unknown)
    {
        var bindings = new N64PadBindings(unknown ? new Dictionary<string, string>
        {
            ["pad_east"] = "unknown", ["pad_north"] = "unknown", ["pad_lt"] = "unknown", ["pad_rt"] = "unknown",
        } : null);
        Assert.Equal(NesButtons.None, bindings.East.Input);
        Assert.Equal(NesButtons.None, bindings.North.Input);
        Assert.Equal(NesButtons.L2, bindings.LeftTrigger.Input);
        Assert.Equal(NesButtons.None, bindings.RightTrigger.Input);
    }

    [Fact]
    public void NormalizesAllThreeByteOrdersWithoutChangingInstalledFiles()
    {
        var data = Directory.CreateTempSubdirectory("arcadary-n64-tests-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] canonical = Cartridge();
            string catalogSha1 = GameChecksum.Sha1(canonical);
            foreach ((string extension, int swap) in new[] { (".z64", 0), (".v64", 1), (".n64", 3) })
            {
                byte[] image = new byte[canonical.Length];
                for (int i = 0; i < image.Length; i++)
                    image[i] = canonical[i ^ swap];
                var identity = core.Import(new MemoryStream(image), "Synthetic" + extension);
                Assert.Equal(GameSystem.N64, identity.System);
                Assert.Equal(catalogSha1, identity.CatalogSha1);
                Assert.Equal(GameChecksum.Sha1(image), identity.FileSha1);
                Assert.Equal(image, File.ReadAllBytes(Path.Combine(data.FullName, "library", identity.FileSha1 + extension)));
            }
            Assert.Throws<InvalidDataException>(() => core.Import(new MemoryStream(new byte[4096]), "Wrong.n64"));
        }
        finally { data.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("loose", ".z64")]
    [InlineData("zip", ".z64.zip")]
    [InlineData("zstandard", ".z64.zst")]
    public void RendersSoftwareFramesAndResumesAcrossSessions(string storage, string extension)
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_MUPEN64PLUS");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_MUPEN64PLUS to the pinned Mupen64Plus-Next build.");
        var data = Directory.CreateTempSubdirectory("arcadary-n64-tests-");
        try
        {
            using var core = new NesCore(data.FullName);
            byte[] cartridge = Cartridge();
            if (storage == "zstandard")
            {
                Assert.SkipUnless(core.CanCompressGameFiles, "libzstd is required for Zstandard tests.");
                core.CompressGameFiles = true;
            }
            var identity = storage == "zip"
                ? core.Import(new MemoryStream(LanGameImportSessionTests.CartridgeZip(("Synthetic.z64", cartridge))), "Synthetic.zip")
                : core.Import(new MemoryStream(cartridge), "Synthetic.z64");
            Assert.Equal(extension, Assert.Single(core.ListGames()).Extension);
            using (var session = core.Start(library!, identity.FileSha1))
            {
                Assert.False(session.HasResume());
                Assert.InRange(session.FramesPerSecond, 59, 61);
                Assert.True(ReachesColor(session, brightChannel: 0, frames: 20), "Expected the red startup picture.");
                Assert.True(ReachesColor(session, brightChannel: 1, frames: 60), "Expected the later green picture.");
                session.SaveResume();
            }

            using var resumed = core.Start(library!, identity.FileSha1);
            Assert.True(resumed.TryResume());
            Assert.True(ReachesColor(resumed, brightChannel: 1, frames: 3), "Expected the saved green picture.");
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public async Task TakesOverTheLiveNintendo64SessionAtAnEditedVideoCut()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_MUPEN64PLUS");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_MUPEN64PLUS to the pinned Mupen64Plus-Next build.");
        var data = Directory.CreateTempSubdirectory("arcadary-n64-takeover-");
        var cancellation = TestContext.Current.CancellationToken;
        try
        {
            string document = "";
            using var core = new NesCore(data.FullName, transport: new NesSavepointTests.Transport(_ =>
                NesSavepointTests.Json(document)));
            await core.SetCatalogConsentAsync(true, cancellation);
            var identity = core.Import(new MemoryStream(Cartridge()), "Synthetic.z64");
            const int target = 20;
            byte[] expectedPicture, expectedNext;
            using (var reference = core.Open(library!, identity.FileSha1, ownSaveDirectory: true, replay: true))
            {
                for (int frame = 0; frame < target; frame++)
                    reference.Step();
                string hash = Convert.ToHexStringLower(reference.PictureSha1());
                document = NesSavepointTests.Document("[[0,20,0,0,0,0]]", NesSavepointTests.Checkpoints((target, hash)),
                    frames: target, videoStart: 0, version: reference.CoreVersion, coreName: reference.CoreName,
                    timeline: """{"frames_per_second":60,"segments":[[5,3],[20,1]]}""");
                expectedPicture = reference.ReplayPicture().Rgba.ToArray();
                reference.Step();
                expectedNext = reference.ReplayPicture().Rgba.ToArray();
            }

            using var savepoint = await core.CreateSavepointAsync(library!, identity.FileSha1, NesSavepointTests.Id,
                0.050, cancellationToken: cancellation, videoFramesPerSecond: 60);
            Assert.Equal(expectedPicture, savepoint.Picture.Rgba.ToArray());
            using var playing = core.Start(library!, identity.FileSha1, savepoint);
            Assert.False(playing.HasResume());
            Assert.Equal(expectedNext, playing.Step().Rgba.ToArray());
            playing.SaveResume();
            Assert.True(playing.HasResume());
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public async Task VerifiedNintendo64CheckpointReplaysTheExactSuffixAndTakesOver()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_MUPEN64PLUS_CHECKPOINTS");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_MUPEN64PLUS_CHECKPOINTS to the checkpoint-enabled build.");
        var data = Directory.CreateTempSubdirectory("arcadary-n64-checkpoint-");
        try
        {
            using var core = new NesCore(data.FullName);
            var identity = core.Import(new MemoryStream(Cartridge()), "Synthetic.z64");
            const int captureFrame = 30, warmupFrames = 8, target = 52;
            N64ReplayCheckpoint? checkpoint = null;
            byte[][] pictures = new byte[target + 2][];
            byte[] followingPicture;
            using (var reference = core.Open(library!, identity.FileSha1, ownSaveDirectory: true, replay: true))
            {
                Assert.True(reference.SupportsN64ReplayCheckpoints);
                for (int frame = 1; frame <= target + 1; frame++)
                {
                    if (frame == captureFrame)
                        checkpoint = reference.StepAndCaptureN64ReplayCheckpoint(NesButtons.None, default);
                    else
                        reference.Step();
                    pictures[frame] = reference.PictureSha1();
                }
                followingPicture = reference.ReplayPicture().Rgba.ToArray();
            }

            Assert.NotNull(checkpoint);
            // The second header field is the render thread count. The picture depends on it, so it must not follow the device.
            Assert.Equal(24u, BitConverter.ToUInt32(checkpoint.State, 4));
            NesRecordingRun[] warmup = [new(NesButtons.None, warmupFrames)];
            using (var mismatch = core.Open(library!, identity.FileSha1, ownSaveDirectory: true, replay: true))
            {
                var error = Assert.Throws<NesSavepointException>(
                    () => mismatch.RestoreN64ReplayCheckpoint(checkpoint, warmup, new byte[20]));
                Assert.Equal(NesSavepointFailure.ReplayMismatch, error.Failure);
            }

            var worker = new LiveReplayWorker();
            using var prepared = await worker.Prepare(() =>
            {
                var replay = core.Open(library!, identity.FileSha1, ownSaveDirectory: true, replay: true);
                try
                {
                    replay.RestoreN64ReplayCheckpoint(checkpoint, warmup, pictures[captureFrame + warmupFrames]);
                    for (int frame = captureFrame + warmupFrames + 1; frame <= target; frame++)
                    {
                        replay.Step();
                        Assert.Equal(pictures[frame], replay.PictureSha1());
                    }
                    return replay.HoldLiveFrame(identity.FileSha1, worker);
                }
                catch
                {
                    replay.Dispose();
                    throw;
                }
            });
            using var live = core.Start(library!, identity.FileSha1, prepared);
            Assert.Equal(followingPicture, live.Step().Rgba.ToArray());
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public async Task ASecondNintendo64JumpStartsFromTheStoredPositionAndADamagedOneIsReplaced()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_MUPEN64PLUS_CHECKPOINTS");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_MUPEN64PLUS_CHECKPOINTS to the checkpoint-enabled build.");
        var data = Directory.CreateTempSubdirectory("arcadary-n64-anchors-");
        var cancellation = TestContext.Current.CancellationToken;
        try
        {
            string document = "";
            using var core = new NesCore(data.FullName, transport: new NesSavepointTests.Transport(_ =>
                NesSavepointTests.Json(document)));
            Assert.SkipUnless(core.CanCompressGameFiles, "libzstd is required for stored replay positions.");
            await core.SetCatalogConsentAsync(true, cancellation);
            var identity = core.Import(new MemoryStream(Cartridge()), "Synthetic.z64");
            const int target = 700;
            byte[] expectedPicture, expectedNext;
            using (var reference = core.Open(library!, identity.FileSha1, ownSaveDirectory: true, replay: true))
            {
                for (int frame = 0; frame < target; frame++)
                    reference.Step();
                document = NesSavepointTests.Document("[[0,700,0,0,0,0]]",
                    NesSavepointTests.Checkpoints((target, Convert.ToHexStringLower(reference.PictureSha1()))), frames: target,
                    videoStart: 0, version: reference.CoreVersion, coreName: reference.CoreName,
                    timeline: """{"frames_per_second":60,"segments":[[700,1]]}""");
                expectedPicture = reference.ReplayPicture().Rgba.ToArray();
                reference.Step();
                expectedNext = reference.ReplayPicture().Rgba.ToArray();
            }

            async Task<int> Jump()
            {
                var replayed = new Replayed();
                using var savepoint = await core.CreateSavepointAsync(library!, identity.FileSha1, NesSavepointTests.Id, 0,
                    replayed, cancellation, videoFramesPerSecond: 60);
                Assert.Equal(expectedPicture, savepoint.Picture.Rgba.ToArray());
                using var playing = core.Start(library!, identity.FileSha1, savepoint);
                Assert.Equal(expectedNext, playing.Step().Rgba.ToArray());
                return replayed.Passes[^1];
            }

            string Stored() => Assert.Single(Directory.GetFiles(Path.Combine(data.FullName, "cache", "replay-anchors")));
            Assert.Equal(target, await Jump());
            byte[] anchor = File.ReadAllBytes(Stored());
            Assert.InRange(await Jump(), 0, 2 * N64ReplayAnchors.WarmupFrames);

            File.WriteAllBytes(Stored(), anchor[..^1]);
            Assert.Equal(target, await Jump());
            Assert.InRange(await Jump(), 0, 2 * N64ReplayAnchors.WarmupFrames);

            // Past the size limit, the positions used longest ago go first.
            using var session = core.Open(library!, identity.FileSha1, ownSaveDirectory: true, replay: true);
            var recording = NesRecording.Parse(System.Text.Encoding.UTF8.GetBytes(document), NesSavepointTests.Id);
            var anchors = new N64ReplayAnchors(Path.Combine(data.FullName, "small"), NesSavepointTests.Id, recording,
                identity.FileSha1, session.CoreHash, maxBytes: 1);
            recording.ReplayInputs(target, anchors.Capturing(session, 0, target), session.PictureSha1, _ => { }, cancellation);
            Assert.Equal(0, anchors.Latest(target));
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public async Task ANintendo64RecordingThatStopsMatchingIsReplayedFromPowerOnOnlyOnce()
    {
        string? library = Environment.GetEnvironmentVariable("ARCADARY_TEST_MUPEN64PLUS_CHECKPOINTS");
        Assert.SkipUnless(File.Exists(library), "Set ARCADARY_TEST_MUPEN64PLUS_CHECKPOINTS to the checkpoint-enabled build.");
        var data = Directory.CreateTempSubdirectory("arcadary-n64-mismatch-");
        var cancellation = TestContext.Current.CancellationToken;
        try
        {
            string document = "";
            using var core = new NesCore(data.FullName, transport: new NesSavepointTests.Transport(_ =>
                NesSavepointTests.Json(document)));
            Assert.SkipUnless(core.CanCompressGameFiles, "libzstd is required for stored replay positions.");
            await core.SetCatalogConsentAsync(true, cancellation);
            var identity = core.Import(new MemoryStream(Cartridge()), "Synthetic.z64");
            using (var reference = core.Open(library!, identity.FileSha1, ownSaveDirectory: true, replay: true))
                document = NesSavepointTests.Document("[[0,2000,0,0,0,0]]",
                    NesSavepointTests.Checkpoints((2000, new string('0', 40))), frames: 2000, videoStart: 0,
                    version: reference.CoreVersion, coreName: reference.CoreName,
                    timeline: """{"frames_per_second":60,"segments":[[1,2000]]}""");

            async Task<Replayed> Jump(int frame)
            {
                var replayed = new Replayed();
                using var savepoint = await core.CreateSavepointAsync(library!, identity.FileSha1, NesSavepointTests.Id,
                    (frame - 1) / 60.0, replayed, cancellation, videoFramesPerSecond: 60);
                return replayed;
            }

            // Two jumps before the failing check leave two positions.
            Assert.Equal([650], (await Jump(650)).Passes);
            await Jump(1300);
            Assert.Equal(2, Directory.GetFiles(Path.Combine(data.FullName, "cache", "replay-anchors")).Length);

            var failed = new Replayed();
            var mismatch = await Assert.ThrowsAsync<NesSavepointException>(() => core.CreateSavepointAsync(library!,
                identity.FileSha1, NesSavepointTests.Id, 1999 / 60.0, failed, cancellation, videoFramesPerSecond: 60));
            Assert.Equal(NesSavepointFailure.ReplayMismatch, mismatch.Failure);
            Assert.Equal(2, failed.Passes.Count);
            Assert.InRange(failed.Passes[0], 700, 750);
            Assert.Equal(2000, failed.Passes[1]);
        }
        finally { data.Delete(recursive: true); }
    }

    /// <summary>The number of frames each pass of a jump set out to replay.</summary>
    private sealed class Replayed : IProgress<NesSavepointProgress>
    {
        internal List<int> Passes { get; } = [];
        public void Report(NesSavepointProgress value)
        {
            if (Passes.Count == 0 || Passes[^1] != value.TargetFrame)
                Passes.Add(value.TargetFrame);
        }
    }

    private static bool ReachesColor(NesSession session, int brightChannel, int frames)
    {
        for (int i = 0; i < frames; i++)
            if (HasColor(session.Step(), brightChannel))
                return true;
        return false;
    }

    private static bool HasColor(NesFrame frame, int brightChannel)
    {
        var pixels = frame.Rgba.Span;
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i + brightChannel] > 100 && pixels[i + 1 - brightChannel] < 30 && pixels[i + 2] < 30)
                return true;
        return false;
    }

    internal static byte[] Cartridge()
    {
        byte[] image = new byte[64 * 1024];
        BinaryPrimitives.WriteUInt32BigEndian(image, 0x80371240);
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(8), 0x80000400);
        "ARCADARY VI TEST    "u8.CopyTo(image.AsSpan(0x20));
        image[0x3e] = (byte)'E';
        int position = 0x40;

        void Write(uint instruction)
        {
            BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(position), instruction);
            position += 4;
        }

        void SetVi(uint register, uint value)
        {
            Write(0x3c090000 | (value >> 16));       // LUI t1, high(value)
            Write(0x35290000 | (value & 0xffff));   // ORI t1, t1, low(value)
            Write(0xad090000 | register);          // SW t1, register(t0)
        }

        void FillFrame(uint color)
        {
            Write(0x3c08a010); // t0 points to the framebuffer in uncached RDRAM.
            Write(0x3c090000 | color);
            Write(0x35290000 | color);
            Write(0x340a9600); // t2 counts the 320 × 240 pixels in pairs.
            Write(0xad090000);
            Write(0x254affff);
            Write(0x1540fffd);
            Write(0x25080004);
        }

        FillFrame(0xf801);
        Write(0x3c08a440); // VI registers.
        SetVi(0x04, 0x00100000);
        SetVi(0x08, 320);
        SetVi(0x0c, 2);
        SetVi(0x14, 0x03e52239);
        SetVi(0x18, 0x020d);
        SetVi(0x1c, 0x0c15);
        SetVi(0x20, 0x0c150c15);
        SetVi(0x24, 0x006c02ec);
        SetVi(0x28, 0x002501ff);
        SetVi(0x2c, 0x000e0204);
        SetVi(0x30, 0x0200);
        SetVi(0x34, 0x0400);
        SetVi(0x00, 0x3002);

        Write(0x400b4800); // MFC0 t3, Count
        Write(0x3c0c0080); // Wait roughly ten frames before changing to green.
        Write(0x400d4800);
        Write(0x01ab6823);
        Write(0x01ac682b);
        Write(0x15a0fffc);
        Write(0);
        FillFrame(0x07c1);
        Write(0x1000ffff); // Keep the frame visible.
        Write(0);
        return image;
    }
}
