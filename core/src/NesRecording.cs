using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Arcadary.Core;

internal readonly record struct NesRecordingRun(NesButtons Buttons, int Frames, GamepadAxes Axes = default);

internal readonly record struct NesRecordingCheckpoint(int Frame, byte[] PictureSha1);

internal readonly record struct NesVideoSegment(int FirstFrame, int Length);

internal sealed record NesVideoTimeline(int FramesPerSecond, NesVideoSegment[] Segments)
{
    internal int TargetFrame(double videoSeconds)
    {
        int length = Segments.Sum(segment => segment.Length);
        // The player supplies the shown frame's timestamp, rounded by the media container.
        int offset = (int)Math.Clamp(Math.Round(videoSeconds * FramesPerSecond), 0, length - 1);
        foreach (var segment in Segments)
        {
            if (offset < segment.Length)
                return segment.FirstFrame + offset;
            offset -= segment.Length;
        }
        throw new InvalidOperationException("The video timeline has no frame at this position.");
    }
}

/// <summary>The player-one inputs of a playthrough from power-on, with a picture hash at the end of each chapter.</summary>
internal sealed record NesRecording(string CoreName, string CoreVersion, int VideoStart, int Frames,
    NesRecordingRun[] Inputs, NesRecordingCheckpoint[] Checkpoints, IReadOnlyDictionary<string, string>? InputOverrides = null,
    NesAmigaRecordingSetup? AmigaSetup = null, NesVideoTimeline? Timeline = null)
{
    internal const int MaxFrames = 8_000_000;
    private const int MaxRuns = 1_000_000;
    private const int MaxCheckpoints = 10_000;
    private const int ReportInterval = 128;

    internal static NesRecording Parse(ReadOnlyMemory<byte> json, string id)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var core = root.GetProperty("core");
            string? name = core.GetProperty("name").GetString(), version = core.GetProperty("version").GetString();
            int frames = root.GetProperty("frames").GetInt32(), videoStart = root.GetProperty("video_start").GetInt32();
            var inputs = root.GetProperty("inputs");
            var checkpoints = root.GetProperty("checkpoints");
            Require(root.GetProperty("id").GetString() == id && name is { Length: > 0 and <= 64 } &&
                version is { Length: > 0 and <= 64 } && frames is > 0 and <= MaxFrames &&
                videoStart >= 0 && videoStart <= frames && inputs.GetArrayLength() is > 0 and <= MaxRuns &&
                checkpoints.GetArrayLength() is > 0 and <= MaxCheckpoints);

            var runs = new NesRecordingRun[inputs.GetArrayLength()];
            long total = 0;
            int index = 0;
            bool n64 = name.Equals(GameSystem.N64.CoreName(), StringComparison.OrdinalIgnoreCase);
            foreach (var run in inputs.EnumerateArray())
            {
                Require(run.GetArrayLength() == (n64 ? 6 : 2));
                int buttons = run[0].GetInt32(), count = run[1].GetInt32();
                Require(buttons is >= 0 and <= ushort.MaxValue && count >= (n64 ? 1 : 0));
                var axes = n64 ? new GamepadAxes(ReadAxis(run[2]), ReadAxis(run[3]), ReadAxis(run[4]), ReadAxis(run[5])) : default;
                total += count;
                runs[index++] = new((NesButtons)buttons, count, axes);
            }
            Require(total == frames);

            var marks = new NesRecordingCheckpoint[checkpoints.GetArrayLength()];
            int last = 0;
            index = 0;
            foreach (var checkpoint in checkpoints.EnumerateArray())
            {
                int frame = checkpoint.GetProperty("frame").GetInt32();
                string? sha1 = checkpoint.GetProperty("picture_sha1").GetString();
                Require(frame > last && frame <= frames && sha1 is { Length: 40 });
                marks[index++] = new(last = frame, Convert.FromHexString(sha1));
            }
            Require(last == frames);
            Dictionary<string, string>? overrides = null;
            if (root.TryGetProperty("input_overrides", out var given))
            {
                overrides = new(StringComparer.Ordinal);
                foreach (var entry in given.EnumerateObject())
                {
                    string? value = entry.Value.GetString();
                    Require(overrides.Count < 32 && entry.Name.Length <= 64 && value is { Length: > 0 and <= 64 });
                    overrides[entry.Name] = value;
                }
            }
            NesAmigaRecordingSetup? amigaSetup = null;
            if (root.TryGetProperty("amiga_setup", out var setup))
            {
                var disks = setup.GetProperty("disk_sha1s");
                Require(disks.GetArrayLength() is >= 1 and <= 20);
                amigaSetup = new NesAmigaRecordingSetup(setup.GetProperty("kickstart").GetString(),
                    disks.EnumerateArray().Select(disk => disk.GetString() ?? "").ToArray(),
                    setup.TryGetProperty("drive_count", out var drives) ? drives.GetInt32() : null);
                Require(amigaSetup.IsValid());
            }
            Require(string.Equals(name, GameSystem.Amiga.CoreName(), StringComparison.OrdinalIgnoreCase) == (amigaSetup is not null));
            NesVideoTimeline? timeline = null;
            if (root.TryGetProperty("video_timeline", out var videoTimeline))
            {
                Require(n64);
                timeline = ParseTimeline(videoTimeline, videoStart, frames);
            }
            return new NesRecording(name, version, videoStart, frames, runs, marks, overrides, amigaSetup, timeline);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new InvalidDataException("The recording document is malformed.", error);
        }
    }

    private static NesVideoTimeline ParseTimeline(JsonElement timeline, int videoStart, int frames)
    {
        int fps = timeline.GetProperty("frames_per_second").GetInt32();
        var segments = timeline.GetProperty("segments");
        Require(fps is 50 or 60 && segments.GetArrayLength() is > 0 and <= 1024);
        var result = new NesVideoSegment[segments.GetArrayLength()];
        int next = Math.Max(1, videoStart), index = 0;
        foreach (var span in segments.EnumerateArray())
        {
            Require(span.GetArrayLength() == 2);
            int start = span[0].GetInt32(), length = span[1].GetInt32();
            Require(start >= next && start <= frames && length > 0 && length <= frames - start + 1);
            result[index++] = new(start, length);
            next = start + length;
        }
        return new(fps, result);
    }

    private static short ReadAxis(JsonElement axis)
    {
        int value = axis.GetInt32();
        Require(value is >= -short.MaxValue and <= short.MaxValue);
        return (short)value;
    }

    private static void Require([DoesNotReturnIf(false)] bool valid)
    {
        if (!valid)
            throw new FormatException();
    }

    /// <summary>The number of frames from power-on after which the game shows the video's picture at that time.</summary>
    internal int TargetFrame(double videoSeconds, double framesPerSecond) =>
        Timeline?.TargetFrame(videoSeconds) ??
        (int)Math.Clamp(VideoStart + Math.Round(videoSeconds * framesPerSecond), Math.Max(1, VideoStart), Frames);

    /// <summary>Run the recorded frames up to the target and compare the picture at each checkpoint on the way.</summary>
    internal void Replay(int target, Action<NesButtons> step, Func<byte[]> pictureSha1, Action<int> report,
        CancellationToken cancellationToken) =>
        ReplayInputs(target, run => step(run.Buttons), pictureSha1, report, cancellationToken);

    internal void ReplayInputs(int target, Action<NesRecordingRun> step, Func<byte[]> pictureSha1, Action<int> report,
        CancellationToken cancellationToken, int start = 0)
    {
        int frame = start, checkpoint = 0;
        while (checkpoint < Checkpoints.Length && Checkpoints[checkpoint].Frame < start)
            checkpoint++;
        ComparePicture();
        foreach (var run in InputsAfter(start))
        {
            for (int end = Math.Min(frame + run.Frames, target); frame < end;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                step(run);
                frame++;
                ComparePicture();
                if (frame % ReportInterval == 0)
                    report(frame);
            }
        }
        report(frame);

        void ComparePicture()
        {
            if (checkpoint >= Checkpoints.Length || Checkpoints[checkpoint].Frame != frame)
                return;
            byte[] actual = pictureSha1();
            if (!actual.AsSpan().SequenceEqual(Checkpoints[checkpoint].PictureSha1))
                throw new NesSavepointException(NesSavepointFailure.ReplayMismatch,
                    new NesRecordingMismatch(checkpoint, Checkpoints.Length, frame, Checkpoints[checkpoint].PictureSha1, actual));
            checkpoint++;
        }
    }

    /// <summary>The inputs that follow the given number of frames, starting with what is left of the run it falls in.</summary>
    internal IEnumerable<NesRecordingRun> InputsAfter(int frame)
    {
        foreach (var run in Inputs)
        {
            if (frame < run.Frames)
                yield return run with { Frames = run.Frames - frame };
            frame = Math.Max(0, frame - run.Frames);
        }
    }
}

/// <summary>The first checkpoint whose picture differs from the recording, with the SHA-1 the core produced.</summary>
internal sealed class NesRecordingMismatch(int checkpoint, int checkpoints, int frame, byte[] expected, byte[] actual) : Exception(
    $"The picture differs from the recording at checkpoint {checkpoint + 1} of {checkpoints}, frame {frame}: " +
    $"expected {Convert.ToHexStringLower(expected)}, got {Convert.ToHexStringLower(actual)}.")
{
    internal int Checkpoint { get; } = checkpoint;
    internal int Checkpoints { get; } = checkpoints;
    internal byte[] Actual { get; } = actual;
}
