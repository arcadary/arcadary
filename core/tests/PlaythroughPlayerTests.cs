using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class PlaythroughPlayerTests
{
    public static bool HasDav1d => File.Exists(Environment.GetEnvironmentVariable("ARCADARY_TEST_DAV1D"));
    private static string Dav1dPath => Environment.GetEnvironmentVariable("ARCADARY_TEST_DAV1D")!;
    private static readonly NesCatalogChapter[] Chapters = [new(0, "Opening", null), new(17, "Next", null)];
    private static string Fixture(int index) => WebmReaderTests.Fixture($"chapter-{index + 1:000}");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory(Skip = "Set ARCADARY_TEST_DAV1D to a local dav1d build.", SkipUnless = nameof(HasDav1d))]
    [InlineData(0, 250, 2, 0)]
    [InlineData(1, 254, 0, 0)]
    public void DecodesI420FramesAndUsesTheSequenceMatrix(int index, int red, int green, int blue)
    {
        using var chapter = new WebmChapter(Fixture(index), Cancellation);
        chapter.Start(Dav1dPath, 0);
        long last = -1;
        int frames = 0;
        while (chapter.TryReadFrame(Cancellation, out var frame))
        {
            Assert.Equal((64, 48), (frame.Width, frame.Height));
            Assert.True(frame.Timestamp > last);
            last = frame.Timestamp;
            if (frames++ != 0)
                continue;
            // Lower red bar of testsrc2, away from a chroma edge.
            var pixel = frame.Rgba.Span.Slice((40 * 64 + 4) * 4, 4);
            Assert.InRange((int)pixel[0], red - 8, red + 8);
            Assert.InRange((int)pixel[1], green - 8, green + 8);
            Assert.InRange((int)pixel[2], blue - 8, blue + 8);
            Assert.Equal(255, pixel[3]);
        }
        Assert.Equal(12, frames);
    }

    [Fact(Skip = "Set ARCADARY_TEST_DAV1D to a local dav1d build.", SkipUnless = nameof(HasDav1d))]
    public async Task PlaysBothChaptersGaplesslyAndPrefetchesEachFileOnce()
    {
        int[] requests = new int[Chapters.Length];
        var prefetched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var player = new PlaythroughPlayer(Dav1dPath, Chapters, (index, _) =>
        {
            Interlocked.Increment(ref requests[index]);
            if (index == 1)
                prefetched.SetResult();
            return Task.FromResult(Fixture(index));
        });
        player.Play();
        await prefetched.Task.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        await Ready(player);
        Assert.Equal(0, player.Position);
        var first = Assert.IsType<PlaythroughFrame>(player.CurrentFrame);
        Assert.Equal(0, first.Timestamp);
        Assert.Same(first, player.CurrentFrame);

        var expected = OpusChapterDecoderTests.Decode("chapter-001").Concat(OpusChapterDecoderTests.Decode("chapter-002")).ToArray();
        var samples = new short[1920]; // Twenty milliseconds of stereo.
        int played = 0;
        long sequence = first.Sequence;
        double frameTime = first.Timestamp;
        bool crossedInOneRead = false;
        while (played < 96_000)
        {
            await Ready(player);
            // Leave 480 frames in chapter one so this read must span the boundary.
            int count = played == 47040
                ? player.ReadAudio(samples.AsSpan(0, 960))
                : player.ReadAudio(samples);
            Assert.True(count > 0);
            Assert.True(expected.AsSpan(2 * played, 2 * count).SequenceEqual(samples.AsSpan(0, 2 * count)));
            crossedInOneRead |= played < 48_000 && played + count > 48_000;
            played += count;
            Assert.Equal(played / 48000.0, player.Position);
            var frame = Assert.IsType<PlaythroughFrame>(player.CurrentFrame);
            Assert.InRange(frame.Timestamp, frameTime, player.Position);
            Assert.True(frame.Sequence >= sequence);
            sequence = frame.Sequence;
            frameTime = frame.Timestamp;
            await Task.Delay(2, Cancellation);
        }
        Assert.True(crossedInOneRead);
        Assert.Equal(1, player.ChapterIndex);
        Assert.InRange(frameTime, 1.5, 2);
        Assert.Equal(2, player.Duration);
        await Until(() =>
        {
            player.ReadAudio(samples);
            return player.IsEnded;
        });
        Assert.False(player.IsPlaying);
        Assert.Equal(new[] { 1, 1 }, requests);
    }

    [Fact(Skip = "Set ARCADARY_TEST_DAV1D to a local dav1d build.", SkipUnless = nameof(HasDav1d))]
    public async Task SeekUsesDecodedLengthsAndPauseStopsTheClock()
    {
        using var player = new PlaythroughPlayer(Dav1dPath, Chapters, (index, _) => Task.FromResult(Fixture(index)));
        player.Seek(1.25);
        await Ready(player);
        Assert.Equal(1, player.ChapterIndex);
        Assert.Equal(1.25, player.Position);

        var samples = new short[960];
        Assert.Equal(0, player.ReadAudio(samples));
        Assert.All(samples, sample => Assert.Equal(0, sample));
        Assert.Equal(1.25, player.Position);
        player.Play();
        Assert.Equal(480, player.ReadAudio(samples));
        var second = OpusChapterDecoderTests.Decode("chapter-002");
        double meanError = samples.Select((sample, i) => Math.Abs(sample - second[2 * 12_000 + i])).Average();
        Assert.InRange(meanError, 0, 200);
        Assert.True(player.Position > 1.25);
        player.Pause();
        double paused = player.Position;
        Assert.Equal(0, player.ReadAudio(samples));
        Assert.All(samples, sample => Assert.Equal(0, sample));
        Assert.Equal(paused, player.Position);

        player.SeekBy(-10);
        await Ready(player);
        Assert.Equal(0, player.Position);
        Assert.Equal(0, player.ChapterIndex);
        player.SeekBy(10);
        await Ready(player);
        Assert.Equal(2, player.Position);
        Assert.Equal(1, player.ChapterIndex);
        Assert.True(player.IsEnded);
    }

    [Fact]
    public async Task ReportsProviderFailureAsAnErrorAndReturnsSilence()
    {
        using var player = new PlaythroughPlayer("unused", Chapters,
            (_, _) => Task.FromException<string>(new IOException("chapter unavailable")));
        player.Play();
        await Until(() => player.Error is not null);
        Assert.Equal("chapter unavailable", player.Error);
        Assert.False(player.IsPlaying);
        Assert.False(player.IsBuffering);
        short[] output = [1, 1, 1, 1];
        Assert.Equal(0, player.ReadAudio(output));
        Assert.Equal(new short[4], output);
        Assert.Equal(0, player.Position);
    }

    [Fact]
    public async Task ReportsMissingDav1dAsAnError()
    {
        using var player = new PlaythroughPlayer("/missing-arcadary-test-libdav1d", [Chapters[0]],
            (_, _) => Task.FromResult(Fixture(0)));
        player.Play();
        await Until(() => player.Error is not null);
        Assert.Contains("missing-arcadary-test-libdav1d", player.Error!);
        Assert.Equal(0, player.ReadAudio(new short[960]));
    }

    private static async Task Ready(PlaythroughPlayer player)
    {
        await Until(() => player.Error is not null || !player.IsBuffering);
        Assert.Null(player.Error);
    }

    private static async Task Until(Func<bool> ready)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!ready())
            await Task.Delay(2, timeout.Token);
    }
}
