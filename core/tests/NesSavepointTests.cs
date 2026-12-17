using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class NesSavepointTests : IDisposable
{
    internal const string Id = "recording-1";
    private const string File1 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Inputs = "[[0,3],[8,2],[0,4]]";
    private readonly string _data = Directory.CreateTempSubdirectory("arcadary-savepoint-tests-").FullName;
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void ReplayPressesTheRecordedButtonsUpToTheTargetAndComparesThePictureAtEachCheckpointOnTheWay()
    {
        // The picture at the end of the recording differs. A target before it is unaffected.
        var recording = Parse(Document(checkpoints: Checkpoints((3, Picture(3)), (9, Picture(0)))));
        var pressed = new List<NesButtons>();
        var reported = new List<int>();
        Func<byte[]> picture = () => Convert.FromHexString(Picture(pressed.Count));

        recording.Replay(6, pressed.Add, picture, reported.Add, Cancellation);
        Assert.Equal(new[] { NesButtons.None, NesButtons.None, NesButtons.None, NesButtons.Start, NesButtons.Start, NesButtons.None }, pressed);
        Assert.Equal(6, reported.Last());

        pressed.Clear();
        var mismatch = Assert.Throws<NesSavepointException>(() => recording.Replay(9, pressed.Add, picture, reported.Add, Cancellation));
        Assert.Equal(NesSavepointFailure.ReplayMismatch, mismatch.Failure);
        Assert.Contains("check 2 of 2", mismatch.Message);
        Assert.Contains($"frame 9: expected {Picture(0)}, got {Picture(9)}", mismatch.InnerException!.Message);
        Assert.Equal(9, pressed.Count);

        pressed.Clear();
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => recording.Replay(6, buttons =>
        {
            pressed.Add(buttons);
            if (pressed.Count == 2)
                cancel.Cancel();
        }, picture, reported.Add, cancel.Token));
        Assert.Equal(2, pressed.Count);
    }

    [Theory]
    [InlineData(0, 455)]
    [InlineData(10.004, 1056)]
    [InlineData(-1, 455)]
    [InlineData(100_000, 6000)]
    public void VideoTimeMapsToAFrameBetweenTheVideoStartAndTheEndOfTheRecording(double seconds, int expected)
    {
        var recording = Parse(Document("[[0,6000]]", Checkpoints((6000, Picture(0))), frames: 6000, videoStart: 455));
        Assert.Equal(expected, recording.TargetFrame(seconds, 60.0988));
    }

    [Fact]
    public void ReplayFromAStoredFrameRunsTheRestOfTheInputsAndChecksLaterPictures()
    {
        var recording = Parse(Document());
        var pressed = new List<NesButtons>();
        // Frame 4 is inside the Start run. The picture check at frame 3 has passed already, the one at frame 9 has not.
        recording.ReplayInputs(9, run => pressed.Add(run.Buttons),
            () => Convert.FromHexString(Picture(4 + pressed.Count)), _ => { }, Cancellation, start: 4);
        Assert.Equal([NesButtons.Start, NesButtons.None, NesButtons.None, NesButtons.None, NesButtons.None], pressed);

        var mismatch = Assert.Throws<NesSavepointException>(() => recording.ReplayInputs(9, _ => { },
            () => Convert.FromHexString(Picture(0)), _ => { }, Cancellation, start: 4));
        Assert.Equal(NesSavepointFailure.ReplayMismatch, mismatch.Failure);

        // A stored frame that has its own check is compared before the replay goes on.
        int steps = 0;
        mismatch = Assert.Throws<NesSavepointException>(() => recording.ReplayInputs(9, _ => steps++,
            () => Convert.FromHexString(Picture(0)), _ => { }, Cancellation, start: 3));
        Assert.Equal(NesSavepointFailure.ReplayMismatch, mismatch.Failure);
        Assert.Equal(0, steps);
    }

    [Theory]
    [InlineData(-1, 4)]
    [InlineData(0, 4)]
    [InlineData(0.017, 5)]
    [InlineData(0.033, 8)]
    [InlineData(0.050, 9)]
    [InlineData(1000, 9)]
    public void EditedVideoTargetsTheShownFrameAcrossCuts(double seconds, int expected)
    {
        var recording = Parse(Document("[[0,9,0,0,0,0]]", coreName: "Mupen64Plus-Next",
            timeline: """{"frames_per_second":60,"segments":[[4,2],[8,2]]}"""));
        Assert.Equal(expected, recording.TargetFrame(seconds, 59.94));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[[0,1]]")]
    [InlineData("[[4,0]]")]
    [InlineData("[[4,4],[7,2]]")]
    [InlineData("[[4,4],[8,3]]")]
    public void RejectsMalformedEditedVideoSegments(string segments) =>
        Assert.Throws<InvalidDataException>(() => Parse(Document("[[0,9,0,0,0,0]]", coreName: "Mupen64Plus-Next",
            timeline: $$"""{"frames_per_second":60,"segments":{{segments}}}""")));

    [Fact]
    public void ARecordingWithoutPrerollStartsAtTheFirstVisibleEmulatedFrame()
    {
        var recording = Parse(Document(videoStart: 0));
        Assert.Equal(1, recording.TargetFrame(0, 60));
    }

    [Fact]
    public void TimeLeftComesFromTheMeasuredReplaySpeedOnceThereIsOne()
    {
        Assert.Null(NesSavepointProgress.At(300, 3600, TimeSpan.FromSeconds(0.5)).SecondsLeft);
        var progress = NesSavepointProgress.At(1200, 3600, TimeSpan.FromSeconds(2));
        Assert.Equal(4, progress.SecondsLeft);
        Assert.Equal(1 / 3.0, progress.Fraction, 6);
    }

    [Fact]
    public async Task RecordingIsFetchedOnceAndThenReadFromDisk()
    {
        int requests = 0;
        using (var catalog = Catalog(request =>
        {
            requests++;
            Assert.Equal("https://api.arcadary.org/v1/recordings/" + Id + ".json", request.RequestUri!.AbsoluteUri);
            return Json(Document());
        }))
        {
            var recording = await catalog.GetRecordingAsync(Id, Cancellation);
            Assert.Equal(("Mesen", "0.9.9", 3, 9), (recording.CoreName, recording.CoreVersion, recording.VideoStart, recording.Frames));
            Assert.Equal(new NesRecordingRun[] { new(NesButtons.None, 3), new(NesButtons.Start, 2), new(NesButtons.None, 4) }, recording.Inputs);
            Assert.Equal(new[] { 3, 9 }, recording.Checkpoints.Select(checkpoint => checkpoint.Frame));
            Assert.Equal(Picture(9), Convert.ToHexStringLower(recording.Checkpoints[1].PictureSha1));
            await catalog.GetRecordingAsync(Id, Cancellation);
        }

        using var offline = Catalog(_ => throw new HttpRequestException("Offline"));
        Assert.Equal(9, (await offline.GetRecordingAsync(Id, Cancellation)).Frames);
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData("[[0,3],[8,2],[0,5]]", null, 9, Id)] // The runs cover more frames than declared.
    [InlineData("[[0,-1],[8,2],[0,8]]", null, 9, Id)]
    [InlineData("[[65536,3],[8,2],[0,4]]", null, 9, Id)]
    [InlineData("[[0,3,0],[8,2],[0,4]]", null, 9, Id)]
    [InlineData("[[0,8000001]]", """[{"frame":8000001,"picture_sha1":"0000000000000000000000000000000000000000"}]""", 8_000_001, Id)]
    [InlineData(Inputs, """[{"frame":9,"picture_sha1":"00"}]""", 9, Id)]
    [InlineData(Inputs, """[{"frame":3,"picture_sha1":"0000000000000000000000000000000000000000"}]""", 9, Id)] // Ends before the last frame.
    [InlineData(Inputs, """[{"frame":9,"picture_sha1":"0000000000000000000000000000000000000000"},{"frame":9,"picture_sha1":"0000000000000000000000000000000000000000"}]""", 9, Id)]
    [InlineData(Inputs, null, 9, "another-recording")]
    public async Task MalformedRecordingIsRejectedAndNotStored(string inputs, string checkpoints, int frames, string id)
    {
        string document = Document(inputs, checkpoints, frames).Replace("\"" + Id + "\"", "\"" + id + "\"");
        using var catalog = Catalog(_ => Json(document));

        await Assert.ThrowsAsync<InvalidDataException>(() => catalog.GetRecordingAsync(Id, Cancellation));
        Assert.False(Directory.Exists(Path.Combine(_data, "recordings")));
    }

    [Fact]
    public async Task SavepointNeedsConsentAndAnAvailableRecording()
    {
        int requests = 0;
        using var core = new NesCore(_data, transport: new Transport(_ =>
        {
            requests++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        Task<NesSavepoint> Create(CancellationToken token) =>
            core.CreateSavepointAsync("unused", File1, Id, 0, cancellationToken: token);

        Assert.Equal(NesSavepointFailure.Unavailable, (await Assert.ThrowsAsync<NesSavepointException>(() => Create(Cancellation))).Failure);
        Assert.Equal(0, requests);

        await core.SetCatalogConsentAsync(true, Cancellation);
        var missing = await Assert.ThrowsAsync<NesSavepointException>(() => Create(Cancellation));
        Assert.Equal(NesSavepointFailure.Unavailable, missing.Failure);
        Assert.Equal(1, requests);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(new CancellationToken(canceled: true)));
    }

    internal static string Picture(int frame) => GameChecksum.Sha1([(byte)frame]);

    internal static string Checkpoints(params (int Frame, string Sha1)[] checkpoints) => "[" + string.Join(",",
        checkpoints.Select(checkpoint => $$"""{"frame":{{checkpoint.Frame}},"picture_sha1":"{{checkpoint.Sha1}}"}""")) + "]";

    internal static string Document(string inputs = Inputs, string checkpoints = null, int frames = 9, int videoStart = 3,
        string version = "0.9.9", string coreName = "Mesen", string timeline = null) => $$"""
        {
          "id":"{{Id}}", "video_id":"video-1", "core":{"name":"{{coreName}}","version":"{{version}}"},
          "video_start":{{videoStart}}, "frames":{{frames}}, "inputs":{{inputs}},
          "checkpoints":{{checkpoints ?? Checkpoints((3, Picture(3)), (9, Picture(9)))}}
          {{(timeline is null ? "" : ",\"video_timeline\":" + timeline)}}
        }
        """;

    private static NesRecording Parse(string document) => NesRecording.Parse(Encoding.UTF8.GetBytes(document), Id);

    internal static HttpResponseMessage Json(string document) =>
        new(HttpStatusCode.OK) { Content = new StringContent(document) };

    private NesCatalog Catalog(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new Uri("https://api.arcadary.org"), _data, new Transport(respond));

    public void Dispose() => Directory.Delete(_data, recursive: true);

    internal sealed class Transport(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
