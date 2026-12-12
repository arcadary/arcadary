using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class PlaythroughPlayerTests
{
    public static bool HasDav1d => File.Exists(Environment.GetEnvironmentVariable("ARCADARY_TEST_DAV1D"));
    private static string Dav1dPath => Environment.GetEnvironmentVariable("ARCADARY_TEST_DAV1D")!;
    private static readonly NesCatalogChapter[] Chapters = [new(0, "Opening", null), new(1, "Next", null)];
    private static string Fixture(int index) => WebmReaderTests.Fixture($"chapter-{index + 1:000}");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact(Skip = "Set ARCADARY_TEST_DAV1D to a local dav1d build.", SkipUnless = nameof(HasDav1d))]
    public void DecodesPackedI420PlanesAndDrainsTheFinalFrame()
    {
        using var chapter = new WebmChapter(Fixture(0), Cancellation);
        using var decoder = new Dav1dDecoder(Dav1dPath);
        chapter.Start(0);
        chapter.StartVideo(decoder);
        var buffer = Array.Empty<byte>();
        Assert.True(chapter.TryReadFrame(decoder, Cancellation, ref buffer, out var frame));
        Assert.Equal((64, 48), (frame.Width, frame.Height));
        Assert.Equal((3072, 768, 768), (frame.Y.Length, frame.U.Length, frame.V.Length));
        Assert.False(frame.Bt709);
        Assert.False(frame.FullRange);
        AssertBar(frame, 4, 40, 81, 90, 240);   // Red.
        AssertBar(frame, 20, 40, 145, 54, 34); // Green.
        AssertBar(frame, 36, 40, 41, 240, 110); // Blue.

        long last = frame.Timestamp;
        int frames = 1;
        while (chapter.TryReadFrame(decoder, Cancellation, ref buffer, out frame))
        {
            Assert.True(frame.Timestamp > last);
            last = frame.Timestamp;
            frames++;
        }
        Assert.Equal(12, frames);
    }

    private static void AssertBar(Dav1dDecoder.Frame frame, int x, int y, int luma, int u, int v)
    {
        int chroma = (y / 2) * 32 + x / 2;
        Assert.InRange((int)frame.Y.Span[y * 64 + x], luma - 8, luma + 8);
        Assert.InRange((int)frame.U.Span[chroma], u - 8, u + 8);
        Assert.InRange((int)frame.V.Span[chroma], v - 8, v + 8);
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
        Assert.Null(player.Duration);
        player.Play();
        await prefetched.Task.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        await Ready(player);
        var initial = player.State;
        Assert.Equal(0, initial.Position);
        Assert.Equal(0, initial.ChapterIndex);
        Assert.True(initial.IsPlaying);
        Assert.False(initial.IsBuffering);
        Assert.False(initial.IsEnded);
        Assert.Null(initial.Error);
        var first = Assert.IsType<PlaythroughFrame>(initial.Frame);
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
            Assert.Equal(frame.Timestamp >= 1, frame.Bt709);
            sequence = frame.Sequence;
            frameTime = frame.Timestamp;
            await Task.Delay(2, Cancellation);
        }
        Assert.True(crossedInOneRead);
        Assert.Equal(1, player.ChapterIndex);
        Assert.InRange(frameTime, 1.5, 2);
        Assert.Equal(2.008, player.State.Duration);
        await Until(() =>
        {
            player.ReadAudio(samples);
            return player.IsEnded;
        });
        Assert.False(player.IsPlaying);
        Assert.Equal(new[] { 1, 1 }, requests);
    }

    [Fact(Skip = "Set ARCADARY_TEST_DAV1D to a local dav1d build.", SkipUnless = nameof(HasDav1d))]
    public async Task MutedScanRecyclesDueFramesBetweenRendersAndRewindsFromTheShownPicture()
    {
        using var player = new PlaythroughPlayer(Dav1dPath, Chapters, (index, _) => Task.FromResult(Fixture(index)));
        player.Play();
        await Ready(player);
        var held = Assert.IsType<PlaythroughFrame>(player.CurrentFrame);
        var luma = held.Y.ToArray();

        // Consume more than a queue of 12 fps video without polling State to help the decoder.
        await Until(() =>
        {
            player.ScanForward(Math.Min(0.2, 0.9 - player.Position));
            return player.Position >= 0.9;
        });
        Assert.True(held.Y.Span.SequenceEqual(luma));
        var shown = Assert.IsType<PlaythroughFrame>(player.CurrentFrame);
        Assert.InRange(shown.Timestamp, 0.65, 0.9);

        player.Pause();
        player.ScanForward(0.2);
        Assert.Equal(0.9, player.Position);
        player.SeekTo(shown.Timestamp - 0.25);
        await Ready(player);
        var rewound = Assert.IsType<PlaythroughFrame>(player.CurrentFrame);
        Assert.InRange(shown.Timestamp - rewound.Timestamp, 0.249, 0.335);
        player.Play();
        Assert.Equal(480, player.ReadAudio(new short[960]));
        Assert.True(player.Position < shown.Timestamp);
    }

    [Fact(Skip = "Set ARCADARY_TEST_DAV1D to a local dav1d build.", SkipUnless = nameof(HasDav1d))]
    public async Task SeekUsesTheCatalogAndLaterCueAndPauseStopsTheClock()
    {
        int openingRequests = 0;
        using var player = new PlaythroughPlayer(Dav1dPath, Chapters, (index, _) =>
        {
            if (index == 0)
                Interlocked.Increment(ref openingRequests);
            return Task.FromResult(Fixture(index));
        });
        player.SeekBy(1.75);
        await Ready(player);
        Assert.Equal(1, player.ChapterIndex);
        Assert.Equal(1.75, player.Position);
        Assert.Equal(0, openingRequests);
        Assert.Equal(1.75, Assert.IsType<PlaythroughFrame>(player.CurrentFrame).Timestamp);

        var samples = new short[960];
        Assert.Equal(0, player.ReadAudio(samples));
        player.Play();
        Assert.Equal(480, player.ReadAudio(samples));
        var second = OpusChapterDecoderTests.Decode("chapter-002");
        double meanError = samples.Select((sample, i) => Math.Abs(sample - second[2 * 36_000 + i])).Average();
        Assert.InRange(meanError, 0, 200);
        Assert.True(player.Position > 1.75);
        player.Pause();
        double paused = player.Position;
        Assert.Equal(0, player.ReadAudio(samples));
        Assert.All(samples, sample => Assert.Equal(0, sample));
        Assert.Equal(paused, player.Position);

        player.SeekBy(1.25 - paused);
        await Ready(player);
        Assert.Equal(1, player.ChapterIndex);
        Assert.Equal(1.25, player.Position);
        Assert.Equal(1.25, Assert.IsType<PlaythroughFrame>(player.CurrentFrame).Timestamp);

        player.SeekBy(-10);
        await Ready(player);
        Assert.Equal(0, player.Position);
        Assert.Equal(0, player.ChapterIndex);
        player.SeekBy(10);
        await Ready(player);
        Assert.Equal(2.008, player.Position);
        Assert.Equal(1, player.ChapterIndex);
        Assert.True(player.IsEnded);
    }

    [Fact(Skip = "Set ARCADARY_TEST_DAV1D to a local dav1d build.", SkipUnless = nameof(HasDav1d))]
    public async Task SeeksDirectlyToTheChapterStartOnTheNormalizedTimeline()
    {
        NesCatalogChapter[] chapters = [Chapters[0] with { Start = 10 }, Chapters[1] with { Start = 11 }];
        using var player = new PlaythroughPlayer(Dav1dPath, chapters,
            (index, _) => Task.FromResult(Fixture(index)));

        Assert.Throws<ArgumentOutOfRangeException>(() => player.SeekToChapter(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => player.SeekToChapter(chapters.Length));
        player.SeekToChapter(1);
        await Ready(player);

        Assert.Equal(1, player.ChapterIndex);
        Assert.Equal(1, player.Position);
        Assert.Equal(1, Assert.IsType<PlaythroughFrame>(player.CurrentFrame).Timestamp);
        Assert.False(player.IsPlaying);
    }

    [Fact(Skip = "Set ARCADARY_TEST_DAV1D to a local dav1d build.", SkipUnless = nameof(HasDav1d))]
    public async Task EvictionSparesPlayingAndPrefetchedChaptersUntilSeekOrDispose()
    {
        const string media = "https://media.arcadary.org";
        string firstUrl = media + "/chapter-001.webm";
        string nextUrl = media + "/chapter-002.webm";
        string coverUrl = media + "/cover.png";
        var directory = Directory.CreateTempSubdirectory("arcadary-evicted-chapter-");
        try
        {
            int firstRequests = 0;
            using var catalog = new NesCatalog(new Uri("https://api.arcadary.org"), directory.FullName,
                new MediaTransport(uri =>
                {
                    if (uri.AbsoluteUri == firstUrl)
                    {
                        Interlocked.Increment(ref firstRequests);
                        return File.ReadAllBytes(Fixture(0));
                    }
                    return uri.AbsoluteUri == nextUrl ? File.ReadAllBytes(Fixture(1)) : [1];
                }), mediaCacheBytes: 1);
            using var player = new PlaythroughPlayer(Dav1dPath, Chapters, async (index, token) =>
            {
                var lease = await catalog.AcquireMediaAsync(index == 0 ? firstUrl : nextUrl, token);
                return (lease.Path, lease);
            });

            player.Play();
            await Ready(player);
            await Until(() => player.Duration is not null);
            string first = Assert.IsType<string>(await catalog.GetMediaPathAsync(firstUrl, Cancellation));
            string next = Assert.IsType<string>(await catalog.GetMediaPathAsync(nextUrl, Cancellation));

            await catalog.GetScreenshotPathAsync(coverUrl, Cancellation);
            Assert.True(player.IsPlaying);
            Assert.Equal(0, player.ChapterIndex);
            Assert.True(File.Exists(first));
            Assert.True(File.Exists(next));

            player.SeekToChapter(1);
            await Ready(player);
            Assert.False(File.Exists(first));
            Assert.True(File.Exists(next));

            player.SeekToChapter(0);
            await Ready(player);
            Assert.Equal(2, firstRequests);
            await Until(() => File.Exists(next));

            player.Dispose();
            Assert.False(File.Exists(first));
            Assert.False(File.Exists(next));
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class MediaTransport(Func<Uri, byte[]> bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes(request.RequestUri!)) });
    }

    [Fact(Skip = "Set ARCADARY_TEST_DAV1D to a local dav1d build.", SkipUnless = nameof(HasDav1d))]
    public async Task PlayRetriesAPrefetchFailureFromTheCurrentPosition()
    {
        var prefetched = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int nextRequests = 0;
        using var player = new PlaythroughPlayer(Dav1dPath, Chapters, (index, _) =>
            index == 1 && Interlocked.Increment(ref nextRequests) == 1 ? prefetched.Task : Task.FromResult(Fixture(index)));
        player.Play();
        await Ready(player);
        Assert.Null(player.Duration);
        var output = new short[1920];
        int played = player.ReadAudio(output);
        Assert.Equal(960, played);
        prefetched.SetException(new IOException("next chapter unavailable"));

        while (played < 48_000)
        {
            await Ready(player);
            played += player.ReadAudio(output);
        }
        await Until(() => player.Error is not null);
        Assert.Equal("Chapter unavailable", player.Error);
        Assert.Equal(1, player.Position);
        Assert.False(player.IsPlaying);

        player.Play();
        await Ready(player);
        Assert.True(player.IsPlaying);
        Assert.Equal(1, player.Position);
        Assert.Equal(1, player.ChapterIndex);
        Assert.Equal(960, player.ReadAudio(output));
        Assert.Equal(1.02, player.Position);
        Assert.Equal(2, nextRequests);
    }

    [Theory(Skip = "Set ARCADARY_TEST_DAV1D to a local dav1d build.", SkipUnless = nameof(HasDav1d))]
    [InlineData(1.76, 1.75)]
    [InlineData(1.98, 1.917)]
    [InlineData(2.004, 1.917)]
    public async Task PausedSeekShowsTheLastFrameAtOrBeforeTheTarget(double target, double expectedTimestamp)
    {
        using var player = new PlaythroughPlayer(Dav1dPath, Chapters, (index, _) => Task.FromResult(Fixture(index)));

        player.SeekBy(target);
        await Ready(player);

        Assert.False(player.IsPlaying);
        Assert.Equal(target, player.Position);
        Assert.Equal(expectedTimestamp, Assert.IsType<PlaythroughFrame>(player.CurrentFrame).Timestamp, 3);
    }

    [Theory]
    [InlineData(null, "Not available offline")]
    [InlineData(HttpStatusCode.NotFound, "Chapter unavailable")]
    public async Task ReportsProviderFailureAsAnErrorAndReturnsSilence(HttpStatusCode? status, string message)
    {
        using var player = new PlaythroughPlayer("unused", Chapters,
            (_, _) => Task.FromException<string>(new HttpRequestException("Provider failure", null, status)));
        player.Play();
        await Until(() => player.Error is not null);
        Assert.Equal(message, player.Error);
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
        Assert.Equal("Chapter unavailable", player.Error);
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
