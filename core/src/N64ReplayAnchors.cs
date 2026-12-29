using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Arcadary.Core;

/// <summary>
/// Positions in a Nintendo 64 recording that a later replay can start from, kept in the app's cache. An anchor is the
/// frame reached <see cref="WarmupFrames"/> after a native capture, with the picture an uninterrupted replay showed there.
/// Entries belong to one recording, game file and core build.
/// </summary>
internal sealed class N64ReplayAnchors(string directory, string recordingId, NesRecording recording, string fileSha1,
    ReadOnlySpan<byte> coreHash, long maxBytes = N64ReplayAnchors.MaxCacheBytes)
{
    internal const string CacheDirectory = "replay-anchors";
    internal const int WarmupFrames = 8;
    // Ten minutes of play bounds a later jump to a few minutes of replay on the Steam Machine.
    internal const int Interval = 36_000;
    // An anchor this close already makes a jump take seconds.
    private const int NearbyFrames = 600;
    private const long MaxCacheBytes = 256L * 1024 * 1024;
    private const int MaxStateBytes = 64 * 1024 * 1024;
    private const int DigestBytes = SHA256.HashSizeInBytes, HeaderBytes = DigestBytes + SHA1.HashSizeInBytes;
    private const string Extension = ".anchor";

    private readonly string _prefix = Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes($"1\n{recordingId}\n{fileSha1}\n{Convert.ToHexStringLower(coreHash)}"))) + "-";

    /// <summary>The last stored anchor at or before the frame, or 0 to replay from power-on.</summary>
    internal int Latest(int frame) => Entries(_prefix + "*" + Extension)
        .Select(file => int.TryParse(Path.GetFileNameWithoutExtension(file.Name).AsSpan(_prefix.Length),
            NumberStyles.None, CultureInfo.InvariantCulture, out int anchor) ? anchor : 0)
        .Where(anchor => anchor > WarmupFrames && anchor <= frame)
        .DefaultIfEmpty().Max();

    /// <summary>Bring a fresh replay session to a stored anchor.</summary>
    internal void Restore(NesSession session, int anchor)
    {
        string path = PathFor(anchor);
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length <= HeaderBytes ||
            !bytes.AsSpan(0, DigestBytes).SequenceEqual(SHA256.HashData(bytes.AsSpan(DigestBytes))))
            throw new InvalidDataException("The stored replay position is damaged.");
        byte[] state = CartridgeCompression.Decompress(bytes.AsSpan(HeaderBytes), MaxStateBytes);
        int capture = anchor - WarmupFrames;
        var held = recording.InputsAfter(capture - 1).First();
        session.RestoreN64ReplayCheckpoint(new N64ReplayCheckpoint(session.CoreHash.ToArray(), state, held.Buttons, held.Axes),
            Warmup(capture), bytes.AsSpan(DigestBytes, SHA1.HashSizeInBytes));
        try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Step a replay from one frame to the target, storing anchors on the way and one just before the target.</summary>
    internal Action<NesRecordingRun> Capturing(NesSession session, int start, int target)
    {
        int frame = start, last = start;
        N64ReplayCheckpoint? captured = null;
        return run =>
        {
            frame++;
            bool due = frame - last >= Interval - WarmupFrames ||
                (target - last > NearbyFrames && frame >= target - 2 * WarmupFrames);
            if (captured is null && due && frame + WarmupFrames <= target)
            {
                // The core cannot capture on every step. The next step tries again.
                captured = session.StepAndCaptureN64ReplayCheckpoint(run.Buttons, run.Axes);
                if (captured is not null)
                    last = frame + WarmupFrames;
                return;
            }
            session.Step(run.Buttons, player1Axes: run.Axes);
            if (captured is not null && frame == last)
            {
                Store(frame, captured.State, session.PictureSha1());
                captured = null;
            }
        };
    }

    internal void Remove(int anchor)
    {
        try { File.Delete(PathFor(anchor)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private NesRecordingRun[] Warmup(int capture)
    {
        int left = WarmupFrames;
        var warmup = new List<NesRecordingRun>();
        foreach (var run in recording.InputsAfter(capture))
        {
            warmup.Add(run with { Frames = Math.Min(run.Frames, left) });
            if ((left -= run.Frames) <= 0)
                break;
        }
        return [.. warmup];
    }

    // The replay goes on without an anchor when the cache cannot be written.
    private void Store(int anchor, byte[] state, byte[] pictureSha1)
    {
        var compressed = CartridgeCompression.Compress(state, state.Length);
        if (compressed.IsEmpty)
            return;
        byte[] bytes = new byte[HeaderBytes + compressed.Length];
        pictureSha1.CopyTo(bytes, DigestBytes);
        compressed.CopyTo(bytes.AsMemory(HeaderBytes));
        SHA256.HashData(bytes.AsSpan(DigestBytes), bytes);
        try
        {
            LibraryPath.RejectLink(directory);
            AtomicFile.Write(PathFor(anchor), bytes);
            Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private void Trim()
    {
        long bytes = 0;
        foreach (var file in Entries("*" + Extension).OrderByDescending(file => file.LastWriteTimeUtc))
            if ((bytes += file.Length) > maxBytes)
                file.Delete();
    }

    private FileInfo[] Entries(string pattern)
    {
        try
        {
            var entries = new DirectoryInfo(directory);
            return entries.LinkTarget is null ? entries.GetFiles(pattern) : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    private string PathFor(int anchor) =>
        Path.Combine(directory, _prefix + anchor.ToString("D8", CultureInfo.InvariantCulture) + Extension);
}
