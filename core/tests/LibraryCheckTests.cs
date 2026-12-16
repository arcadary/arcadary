#nullable enable

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Arcadary.LibraryCheck;
using Xunit;

namespace Arcadary.Core.Tests;

[Collection("NES sessions")]
public sealed class LibraryCheckTests : IDisposable
{
    private static readonly string[] Titles = ["Power on", "Title screen", "Round 1"];
    private static readonly int[][][] Chapters = [[[0, 4]], [[8, 2], [0, 3]], [[1, 5], [0, 2], [128, 3]]];
    private readonly string _root = Directory.CreateTempSubdirectory("arcadary-library-check-tests-").FullName;

    [Fact]
    public async Task ReplaysEachFiledRecordingAndReportsTheFirstChangedCheckpoint()
    {
        string cores = Directory.CreateDirectory(Path.Combine(_root, "cores")).FullName;
        string mesen = await NesCoreTests.BuildCoreAsync(Path.Combine(cores, VerifiedLibrary.CoreFile(GameSystem.Nes)), "replay-core.c");
        byte[] cartridge = NesCoreTests.Cartridge();
        string sha1 = GameChecksum.Sha1(cartridge);
        string game = Directory.CreateDirectory(Path.Combine(_root, "Verified", "NES", "S", "Synthetic (2026)")).FullName;
        using (var zip = ZipFile.Open(Path.Combine(game, $"Synthetic (USA) ({sha1[..6]}).nes.zip"), ZipArchiveMode.Create))
        using (var entry = zip.CreateEntry("Synthetic (USA).nes").Open())
            entry.Write(cartridge);
        Directory.CreateDirectory(Path.Combine(_root, "Verified", "N64", "S", "Super Mario 64 (1996)"));
        string[] pictures = Seal(mesen, cartridge);
        WriteRecording(game, sha1, pictures);
        string[] Files() => Directory.GetFiles(game, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
        string[] filed = Files();
        var options = new LibraryCheckOptions(_root, cores);

        var passed = VerifiedLibrary.Run(options);
        Assert.Equal(new[] { "identity pass", "replay pass", "play-from-here pass" },
            passed.Results.Select(result => $"{result.Check} {LibraryReport.Name(result.Outcome)}"));
        Assert.Equal("Savepoints at 2 chapter boundaries match continuous playback at the next chapter end.", passed.Results[2].Detail);
        Assert.Equal(new[] { "N64" }, passed.SkippedSystems);
        Assert.True(passed.Green);

        var missing = VerifiedLibrary.Run(options with { Route = "missing" });
        Assert.False(missing.Green);
        Assert.Contains(missing.Results, result => result.Outcome == Outcome.MissingEvidence);

        pictures[1] = new string('0', 40);
        WriteRecording(game, sha1, pictures);
        var failed = VerifiedLibrary.Run(options);
        var replay = Assert.Single(failed.Results, result => result.Check == VerifiedLibrary.Replay);
        Assert.Equal(Outcome.Fail, replay.Outcome);
        Assert.StartsWith("Chapter 2 (Title screen) ends on frame 9 with picture SHA-1 ", replay.Detail);
        Assert.EndsWith($", expected {pictures[1]}.", replay.Detail);
        Assert.Equal($"mise run test:library -- --library '{_root}' --system 'NES' --game 'Synthetic (2026)' --release {sha1} --route 'main'",
            replay.Rerun);
        Assert.False(failed.Green);
        Assert.Equal(Outcome.Fail, Assert.Single(failed.Results, result => result.Check == VerifiedLibrary.PlayFromHere).Outcome);
        Assert.Equal(filed, Files());
    }

    [Fact]
    public void TranslatesC64RecordingSettingsIntoTheLaunchersInputOverrides()
    {
        var root = new JsonObject { ["startKey"] = "F7" };
        var options = new JsonObject
        {
            ["vice_joyport"] = "1",
            ["vice_c64_model"] = "C64 NTSC",
            ["vice_sound_sample_rate"] = "48000",
            ["vice_drive_true_emulation"] = "disabled",
        };
        Assert.Equal("""{"joystick_port":"port_1","video_standard":"ntsc","start_key":"f7"}""",
            VerifiedLibrary.C64Overrides(root, options).ToJsonString());
        Assert.Equal("{}", VerifiedLibrary.C64Overrides(new JsonObject(), null).ToJsonString());
        Assert.Equal("""{"true_drive_emulation":"enabled","start_key":"f7"}""",
            VerifiedLibrary.C64Overrides(root, new JsonObject { ["vice_drive_true_emulation"] = "enabled" }).ToJsonString());
        Assert.Throws<NotSupportedException>(() => VerifiedLibrary.C64Overrides(root, new JsonObject { ["vice_drive_sound_emulation"] = "20" }));
        Assert.Throws<NotSupportedException>(() => VerifiedLibrary.C64Overrides(new JsonObject { ["startKey"] = "RUNSTOP" }, null));
        var mapped = new JsonObject { ["selectKey"] = "Return", ["buttonActions"] = new JsonObject { ["y"] = "run_stop", ["l2"] = "fire" } };
        Assert.Equal("""{"select_key":"return","y_action":"run_stop","l2_action":"fire"}""", VerifiedLibrary.C64Overrides(mapped, null).ToJsonString());
        Assert.Throws<NotSupportedException>(() => VerifiedLibrary.C64Overrides(
            new JsonObject { ["buttonActions"] = new JsonObject { ["y"] = "mouse_left" } }, null));
    }

    [Fact]
    public void TranslatesAmigaDriveCountAndButtonActions()
    {
        string boot = new('a', 40);
        var disks = new JsonArray(Enumerable.Range(1, 4).Select(disk => (JsonNode)new JsonObject { ["sha1"] = new string((char)('0' + disk), 40) }).ToArray());
        var root = new JsonObject { ["disks"] = disks, ["buttonActions"] = new JsonObject { ["start"] = "f1", ["y"] = "mouse_right" } };
        JsonObject Options(string multidrive) => new() { ["puae_model"] = "A500PLUS", ["puae_kickstart"] = "kick37175.A500", ["puae_floppy_multidrive"] = multidrive };

        var (setup, actions) = VerifiedLibrary.AmigaSetup(root, Options("enabled"), boot);
        Assert.Equal("a500plus-2.04", (string?)setup["kickstart"]);
        Assert.Equal(5, setup["disk_sha1s"]!.AsArray().Count);
        Assert.Equal(4, (int?)setup["drive_count"]);
        Assert.Equal("""{"start_action":"f1","y_action":"mouse_right"}""", actions.ToJsonString());
        Assert.Equal(1, (int?)VerifiedLibrary.AmigaSetup(root, Options("disabled"), boot).Setup["drive_count"]);
        Assert.Throws<NotSupportedException>(() => VerifiedLibrary.AmigaSetup(root, null, boot));
        Assert.Throws<NotSupportedException>(() => VerifiedLibrary.AmigaSetup(
            new JsonObject { ["buttonActions"] = new JsonObject { ["y"] = "run_stop" } }, null, boot));
        Assert.Throws<NotSupportedException>(() => VerifiedLibrary.AmigaSetup(new JsonObject { ["selectKey"] = "Return" }, null, boot));
    }

    [Fact]
    public void ReportsMissingAmigaDisksAndFirmwareBeforeReplay()
    {
        string game = Directory.CreateDirectory(Path.Combine(_root, "Verified", "Amiga", "S", "Synthetic (2026)")).FullName;
        var boot = new byte[901_120];
        string bootSha1 = GameChecksum.Sha1(boot);
        File.WriteAllBytes(Path.Combine(game, $"Synthetic Disk 1 ({bootSha1[..6]}).adf"), boot);
        var second = new byte[boot.Length];
        second[0] = 1;
        string secondSha1 = GameChecksum.Sha1(second);
        WriteRecording(game, bootSha1, Enumerable.Repeat(new string('0', 40), Chapters.Length).ToArray());
        string recordingPath = Path.Combine(game, "_playthroughs", bootSha1, "public", "recording.json");
        var recording = JsonNode.Parse(File.ReadAllText(recordingPath))!.AsObject();
        recording["system"] = "amiga";
        recording["coreName"] = "PUAE";
        recording["disks"] = new JsonArray(new JsonObject { ["sha1"] = secondSha1 });
        recording["options"] = new JsonObject { ["puae_floppy_multidrive"] = "enabled" };
        File.WriteAllText(recordingPath, recording.ToJsonString());

        var options = new LibraryCheckOptions(_root, _root, System: "amiga");
        var missingDisk = Assert.Single(VerifiedLibrary.Run(options).Results, result => result.Check == VerifiedLibrary.Replay);
        Assert.Equal(Outcome.MissingEvidence, missingDisk.Outcome);
        Assert.Contains(secondSha1, missingDisk.Detail);

        File.WriteAllBytes(Path.Combine(game, $"Synthetic Disk 2 ({secondSha1[..6]}).adf"), second);
        var missingFirmware = Assert.Single(VerifiedLibrary.Run(options).Results, result => result.Check == VerifiedLibrary.Replay);
        Assert.Equal(Outcome.MissingEvidence, missingFirmware.Outcome);
        Assert.Contains("kick34005.A500", missingFirmware.Detail);
    }

    [Fact]
    public void FailsIdentityWhenAFiledRecordingHasNoMatchingRelease()
    {
        const string sha1 = "0d38ea51ac34a21caf2103650cb5cc07ea979bf3";
        string game = Directory.CreateDirectory(Path.Combine(_root, "Verified", "NES", "S", "Synthetic (2026)")).FullName;
        WriteRecording(game, sha1, Enumerable.Repeat(new string('0', 40), Chapters.Length).ToArray());

        var report = VerifiedLibrary.Run(new LibraryCheckOptions(_root, _root, Release: sha1));
        var identity = Assert.Single(report.Results, result => result.Check == VerifiedLibrary.Identity);

        Assert.Equal(Outcome.Fail, identity.Outcome);
        Assert.Equal(sha1, identity.Sha1);
        Assert.False(report.Green);
    }

    private string[] Seal(string mesen, byte[] cartridge)
    {
        using var core = new NesCore(Path.Combine(_root, "seal"));
        string file = core.Import(new MemoryStream(cartridge)).FileSha1;
        using var session = core.Open(mesen, file, ownSaveDirectory: true, replay: true);
        return Chapters.Select(runs =>
        {
            foreach (var run in runs)
                for (int i = 0; i < run[1]; i++)
                    session.Step((NesButtons)run[0]);
            return Convert.ToHexStringLower(session.PictureSha1());
        }).ToArray();
    }

    private static void WriteRecording(string game, string sha1, string[] pictures)
    {
        string folder = Directory.CreateDirectory(Path.Combine(game, "_playthroughs", sha1, "public")).FullName;
        var chapters = Chapters.Select((runs, index) => (JsonNode)new JsonObject
        {
            ["title"] = Titles[index],
            ["runs"] = new JsonArray(runs.Select(run => (JsonNode)new JsonArray(run[0], run[1])).ToArray()),
            ["pictureSha1"] = pictures[index],
        });
        // An earlier build of the same core made the recording.
        var recording = new JsonObject
        {
            ["system"] = "nes", ["gameSha1"] = sha1, ["coreName"] = "Mesen", ["coreVersion"] = "0.9.8", ["options"] = new JsonObject(),
            ["videoStart"] = 4, ["chapters"] = new JsonArray(chapters.ToArray()),
        };
        File.WriteAllText(Path.Combine(folder, "recording.json"), recording.ToJsonString());
        File.WriteAllText(Path.Combine(folder, "..", "manifest.json"), $$"""{"gameSha1":"{{sha1}}","videoStart":4}""");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
