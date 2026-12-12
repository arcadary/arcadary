namespace Arcadary.Core;

public sealed record PlaythroughFrame(int Width, int Height, long Sequence, double Timestamp, bool Bt709, bool FullRange,
    ReadOnlyMemory<byte> Y, ReadOnlyMemory<byte> U, ReadOnlyMemory<byte> V)
{
    public double? FramesPerSecond { get; init; }
}

public sealed class PlaythroughPlayer : IDisposable
{
    public readonly record struct PlaybackState(PlaythroughFrame? Frame, string? Error, bool IsBuffering,
        bool IsEnded, bool IsPlaying, int ChapterIndex, double Position, double? Duration)
    {
        public Exception? ErrorDetail { get; init; }
    }

    public const int SampleRate = WebmTime.SampleRate;
    private const int AudioTarget = SampleRate / 2;
    private const int AudioLowWater = AudioTarget / 2;
    private const int AudioCapacity = AudioTarget + OpusChapterDecoder.MaxPacketFrames;
    private const int VideoCapacity = 5;
    private const int FrameSlots = VideoCapacity + 2;
    private readonly string _dav1dPath;
    private readonly Func<int, CancellationToken, Task<(string Path, IDisposable? Lease)>> _provider;
    private readonly double[] _starts;
    private readonly Queue<BufferedFrame> _video = new(VideoCapacity);
    private readonly byte[]?[] _frameBuffers = new byte[FrameSlots][];
    // Each slot is free, being decoded, queued, or held by the current frame.
    private readonly Queue<int> _freeFrameSlots = new(Enumerable.Range(0, FrameSlots));
    private readonly object _gate = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Task _worker;
    private CancellationTokenSource? _work;
    private Dav1dDecoder? _dav1d;
    private BufferedChapter? _opened, _active, _next;
    private PlaythroughFrame? _frame;
    private int _displaySlot = -1;
    private long _position, _target, _sequence;
    private double? _duration;
    private int _chapterIndex;
    private Exception? _error;
    private bool _playing, _ended, _seeking, _hasRequest, _disposed;

    public PlaythroughPlayer(string dav1dPath, IReadOnlyList<NesCatalogChapter> chapters,
        Func<int, CancellationToken, Task<string>> chapterFileProvider)
        : this(dav1dPath, chapters, WrapProvider(chapterFileProvider)) { }

    internal PlaythroughPlayer(string dav1dPath, IReadOnlyList<NesCatalogChapter> chapters,
        Func<int, CancellationToken, Task<(string Path, IDisposable? Lease)>> chapterFileProvider)
    {
        ArgumentException.ThrowIfNullOrEmpty(dav1dPath);
        ArgumentNullException.ThrowIfNull(chapters);
        ArgumentNullException.ThrowIfNull(chapterFileProvider);
        if (chapters.Count == 0)
            throw new ArgumentException("A playthrough needs at least one chapter.", nameof(chapters));

        _dav1dPath = dav1dPath;
        _provider = chapterFileProvider;
        Chapters = Array.AsReadOnly(chapters.ToArray());
        _starts = new double[Chapters.Count];
        double origin = Chapters[0].Start ?? (Chapters.Count == 1 ? 0 : double.NaN);
        if (!double.IsFinite(origin))
            throw new ArgumentException("The first chapter needs a finite start.", nameof(chapters));
        for (int index = 1; index < Chapters.Count; index++)
        {
            double start = (Chapters[index].Start ?? double.NaN) - origin;
            if (!double.IsFinite(start) || WebmTime.FramesFromSeconds(start) <= WebmTime.FramesFromSeconds(_starts[index - 1]))
                throw new ArgumentException("Chapter starts must be finite and strictly increasing.", nameof(chapters));
            _starts[index] = start;
        }
        _worker = Task.Run(DecodeAsync);
    }

    private static Func<int, CancellationToken, Task<(string Path, IDisposable? Lease)>> WrapProvider(
        Func<int, CancellationToken, Task<string>> chapterFileProvider)
    {
        ArgumentNullException.ThrowIfNull(chapterFileProvider);
        return async (index, token) =>
            (await chapterFileProvider(index, token).WaitAsync(token).ConfigureAwait(false), null);
    }

    public IReadOnlyList<NesCatalogChapter> Chapters { get; }
    public double Position { get { lock (_gate) return WebmTime.SecondsFromFrames(_position); } }
    public double? Duration { get { lock (_gate) return _duration; } }
    public int ChapterIndex { get { lock (_gate) return _chapterIndex; } }
    public bool IsPlaying { get { lock (_gate) return _playing; } }
    public bool IsEnded { get { lock (_gate) return _ended; } }
    public bool IsBuffering { get { lock (_gate) return IsBufferingLocked(); } }
    public string? Error { get { lock (_gate) return ErrorMessage(_error); } }

    // Upload the planes before the next call that advances or clears the current frame.
    public PlaybackState State
    {
        get
        {
            lock (_gate)
                return new PlaybackState(GetCurrentFrameLocked(), ErrorMessage(_error), IsBufferingLocked(), _ended, _playing,
                    _chapterIndex, WebmTime.SecondsFromFrames(_position), _duration) { ErrorDetail = _error };
        }
    }

    public PlaythroughFrame? CurrentFrame { get { lock (_gate) return GetCurrentFrameLocked(); } }

    private static string? ErrorMessage(Exception? error) => error switch
    {
        null => null,
        HttpRequestException { StatusCode: null } or HttpIOException or OperationCanceledException => "Not available offline",
        _ => "Chapter unavailable",
    };

    private bool IsBufferingLocked() =>
        !_disposed && !_ended && _error is null && (_seeking || (_playing && _active?.Audio.Count is null or 0));

    private PlaythroughFrame? GetCurrentFrameLocked()
    {
        if (_active is { } chapter && PresentFrames(chapter))
            Wake();
        return _frame;
    }

    public void Play()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_ended)
                return;
            _playing = true;
            if (_error is not null || _active is null && !_seeking)
                RequestSeek(_position);
        }
    }

    public void Pause()
    {
        lock (_gate) _playing = false;
    }

    public void SeekBy(double delta)
    {
        lock (_gate) RequestSeek(WebmTime.FramesFromSeconds(WebmTime.SecondsFromFrames(_seeking ? _target : _position) + delta));
    }

    public void SeekTo(double seconds)
    {
        lock (_gate) RequestSeek(WebmTime.FramesFromSeconds(seconds));
    }

    public void SeekToChapter(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _starts.Length);
        SeekTo(_starts[index]);
    }

    private void RequestSeek(long target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _work?.Cancel();
        _target = _duration is { } duration ? Math.Min(target, WebmTime.FramesFromSeconds(duration)) : target;
        _hasRequest = _seeking = true;
        _ended = false;
        _error = null;
        _active = _next = null;
        DiscardFrames();
        ClearFrame();
        Wake();
    }

    // Returns the number of media frames copied. Each frame is two interleaved samples.
    // The destination is always filled, with silence wherever playable PCM is unavailable.
    public int ReadAudio(Span<short> stereoInterleaved)
    {
        stereoInterleaved.Clear();
        return AdvanceAudio(stereoInterleaved, stereoInterleaved.Length / 2);
    }

    // Consume muted PCM without copying it. One 12x tick at 60 Hz needs 200 ms;
    // slow decoders should slow the scan instead of accumulating seconds of lag.
    public void ScanForward(double seconds) =>
        AdvanceAudio([], (int)Math.Min(SampleRate, WebmTime.FramesFromSeconds(seconds)));

    private int AdvanceAudio(Span<short> output, int requested)
    {
        lock (_gate)
        {
            if (!_playing || _seeking || _disposed)
                return 0;
            int written = 0;
            bool needsAudio = false;
            while (_active is { } chapter)
            {
                int remaining = requested - written;
                if (output.IsEmpty && !chapter.VideoDone)
                    remaining = (int)Math.Clamp(chapter.DecodedThrough + SampleRate / 4 - _position, 0, remaining);
                int count = chapter.Audio.Read(output.IsEmpty ? [] : output[(2 * written)..], remaining);
                written += count;
                _position += count;
                needsAudio |= chapter.Audio.Count < AudioLowWater;
                if (!chapter.AudioDone || chapter.Audio.Count != 0)
                    break;

                PresentFrames(chapter);
                if (_next is { } next)
                {
                    DiscardFrames(chapter.Index);
                    _position = next.Start;
                    _active = next;
                    _next = null;
                    _chapterIndex = next.Index;
                }
                else
                {
                    if (chapter.Index == Chapters.Count - 1)
                        EndPlayback();
                    break;
                }
            }
            if (needsAudio || _video.Count == VideoCapacity)
                Wake();
            return written;
        }
    }

    private void EndPlayback()
    {
        _ended = true;
        _playing = _seeking = false;
        _active = _next = null;
    }

    private bool PresentFrames(BufferedChapter chapter)
    {
        bool advanced = false;
        long timestamp = WebmTime.NanosecondsFromFrames(_position - chapter.Start);
        while (_video.TryPeek(out var item) && item.Chapter == chapter.Index && item.Frame.Timestamp <= timestamp)
        {
            _video.Dequeue();
            ClearFrame();
            _displaySlot = item.Slot;
            var frame = item.Frame;
            _frame = new PlaythroughFrame(frame.Width, frame.Height, ++_sequence,
                WebmTime.SecondsFromFrames(chapter.Start) + WebmTime.SecondsFromNanoseconds(frame.Timestamp),
                frame.Bt709, frame.FullRange, frame.Y, frame.U, frame.V) { FramesPerSecond = chapter.Decoder.FramesPerSecond };
            advanced = true;
        }
        return advanced;
    }

    private void ClearFrame()
    {
        if (_displaySlot >= 0)
            _freeFrameSlots.Enqueue(_displaySlot);
        _displaySlot = -1;
        _frame = null;
    }

    private void DiscardFrames(int throughChapter = int.MaxValue)
    {
        while (_video.TryPeek(out var frame) && frame.Chapter <= throughChapter)
            _freeFrameSlots.Enqueue(_video.Dequeue().Slot);
    }

    private async Task DecodeAsync()
    {
        while (true)
        {
            await _wake.WaitAsync().ConfigureAwait(false);
            CancellationTokenSource work;
            long target;
            lock (_gate)
            {
                if (_disposed)
                    return;
                if (!_hasRequest)
                    continue;
                _hasRequest = false;
                _work = work = new CancellationTokenSource();
                target = _target;
            }

            try { await DecodeFromAsync(target, work.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (!work.IsCancellationRequested)
                    {
                        _error = ex;
                        _playing = _seeking = false;
                    }
                }
            }
            finally
            {
                BufferedChapter? closed = null;
                lock (_gate)
                {
                    if (_opened is { } opened && (_disposed || !_hasRequest || opened.Index != ChapterAt(_target)))
                    {
                        closed = opened;
                        _opened = null;
                    }
                    _work = null;
                    work.Dispose();
                    if (_disposed || _hasRequest)
                        Wake();
                }
                closed?.Dispose();
            }
        }
    }

    private int ChapterAt(long target)
    {
        int index = _starts.Length - 1;
        while (WebmTime.FramesFromSeconds(_starts[index]) > target)
            index--;
        return index;
    }

    private async Task DecodeFromAsync(long target, CancellationToken token)
    {
        int index = ChapterAt(target);
        if (_opened?.Index != index)
        {
            _opened?.Dispose();
            _opened = null;
            _opened = await OpenChapterAsync(index, token).ConfigureAwait(false);
        }

        var current = _opened;
        if (Duration is { } duration && target >= WebmTime.FramesFromSeconds(duration))
        {
            _dav1d?.Flush();
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                _position = WebmTime.FramesFromSeconds(duration);
                _chapterIndex = index;
                EndPlayback();
            }
            return;
        }

        using var prefetchCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<BufferedChapter>? prefetch = Prefetch(index, prefetchCancellation.Token);
        BufferedChapter? next = null;
        Exception? nextError = null;
        try
        {
            current.StartAt(target - current.Start);
            _dav1d ??= new Dav1dDecoder(_dav1dPath);
            while (Feed(current, token)) { }
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                _active = current;
                _position = target;
                _chapterIndex = index;
                _seeking = false;
                if (current.AudioDone && current.Audio.Count == 0 && index == Chapters.Count - 1)
                {
                    PresentFrames(current);
                    EndPlayback();
                }
            }

            while (true)
            {
                bool moved, waitingForNext;
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    if (_ended)
                        return;
                    moved = _active != current;
                    waitingForNext = current.AudioDone && current.Audio.Count == 0;
                }
                if (moved)
                {
                    var previous = current;
                    _opened = current = next!;
                    next = null;
                    previous.Dispose();
                    prefetch = Prefetch(current.Index, prefetchCancellation.Token);
                    continue;
                }

                if (prefetch is { IsCompleted: true } ready)
                {
                    prefetch = null;
                    try { next = ready.GetAwaiter().GetResult(); }
                    catch (Exception ex) when (!token.IsCancellationRequested) { nextError = ex; }
                    lock (_gate)
                    {
                        token.ThrowIfCancellationRequested();
                        _next = next;
                    }
                }

                bool fed = Feed(current, token);
                // Audio is prepared independently. The video context changes hands after the
                // current chapter's last frame or when its audio has crossed the boundary.
                if (next is not null && nextError is null && current.VideoDone)
                {
                    try { fed |= FeedVideo(next, token); }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        lock (_gate)
                        {
                            if (_active != current)
                                throw;
                            _next = null;
                            nextError = ex;
                        }
                    }
                }
                if (nextError is not null && waitingForNext)
                    throw nextError;
                if (!fed)
                    await _wake.WaitAsync(token).ConfigureAwait(false);
            }
        }
        finally
        {
            if (prefetch is not null)
            {
                prefetchCancellation.Cancel();
                try { next = await prefetch.ConfigureAwait(false); }
                catch (Exception) { } // An abandoned prefetch has no effect on playback.
            }
            lock (_gate)
            {
                _active = _next = null;
                DiscardFrames();
                if (next is not null && _hasRequest && next.Index == ChapterAt(_target))
                    (_opened, next) = (next, current);
            }
            next?.Dispose();
        }
    }

    private async Task<BufferedChapter> OpenChapterAsync(int index, CancellationToken token)
    {
        var (path, lease) = await _provider(index, token).ConfigureAwait(false);
        WebmChapter decoder;
        try
        {
            token.ThrowIfCancellationRequested();
            decoder = new WebmChapter(path, token);
        }
        catch
        {
            lease?.Dispose();
            throw;
        }
        if (index == _starts.Length - 1 && decoder.Duration is { } duration)
        {
            lock (_gate) _duration = _starts[index] + duration;
        }
        return new BufferedChapter(index, WebmTime.FramesFromSeconds(_starts[index]), decoder, lease);
    }

    private Task<BufferedChapter>? Prefetch(int current, CancellationToken token)
    {
        if (current + 1 == Chapters.Count)
            return null;

        var task = Task.Run(async () =>
        {
            var chapter = await OpenChapterAsync(current + 1, token).ConfigureAwait(false);
            try
            {
                chapter.StartAt(0);
                while (FeedAudio(chapter, token)) { }
                return chapter;
            }
            catch
            {
                chapter.Dispose();
                throw;
            }
        }, token);
        _ = task.ContinueWith(_ =>
        {
            lock (_gate)
                if (!_disposed)
                    Wake();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private bool Feed(BufferedChapter chapter, CancellationToken token)
    {
        bool audio = FeedAudio(chapter, token);
        return FeedVideo(chapter, token) || audio;
    }

    private bool FeedAudio(BufferedChapter chapter, CancellationToken token)
    {
        lock (_gate)
            if (chapter.AudioDone || chapter.Audio.Count >= AudioTarget)
                return false;

        bool read = chapter.Decoder.TryReadAudio(token, out var samples);
        lock (_gate)
        {
            if (read)
                chapter.Audio.Write(samples);
            else
                chapter.AudioDone = true;
        }
        return true;
    }

    private bool FeedVideo(BufferedChapter chapter, CancellationToken token)
    {
        int slot;
        lock (_gate)
        {
            if (chapter.VideoDone || _chapterIndex > chapter.Index && _active is not null)
                return false;
            if (_video.Count == VideoCapacity)
            {
                // Only coalesce when the clock has passed the entire active queue.
                // Keep the newest due frame and leave the held display slot alone.
                if (_active != chapter || _position <= chapter.DecodedThrough)
                    return false;
                while (_video.Count > 1)
                    _freeFrameSlots.Enqueue(_video.Dequeue().Slot);
            }
            slot = _freeFrameSlots.Dequeue();
        }

        try
        {
            if (!chapter.VideoStarted)
            {
                chapter.Decoder.StartVideo(_dav1d!);
                chapter.VideoStarted = true;
            }
            if (!chapter.Decoder.TryReadFrame(_dav1d!, token, ref _frameBuffers[slot], out var frame))
            {
                lock (_gate) chapter.VideoDone = true;
                return true;
            }

            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (!_ended && (_active is null || _chapterIndex <= chapter.Index))
                {
                    chapter.DecodedThrough = chapter.Start + WebmTime.FramesFromNanoseconds(frame.Timestamp);
                    _video.Enqueue(new BufferedFrame(chapter.Index, slot, frame));
                    slot = -1;
                }
            }
            return true;
        }
        finally
        {
            if (slot >= 0)
                lock (_gate) _freeFrameSlots.Enqueue(slot);
        }
    }

    private void Wake()
    {
        if (_wake.CurrentCount == 0)
            _wake.Release();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _playing = _seeking = false;
            _active = _next = null;
            ClearFrame();
            _work?.Cancel();
            Wake();
        }
        _worker.GetAwaiter().GetResult();
        _opened?.Dispose();
        _dav1d?.Dispose();
        _wake.Dispose();
    }

    private sealed class BufferedChapter(int index, long start, WebmChapter decoder, IDisposable? lease) : IDisposable
    {
        internal int Index { get; } = index;
        internal long Start { get; } = start;
        internal WebmChapter Decoder { get; } = decoder;
        internal readonly AudioBuffer Audio = new();
        internal long DecodedThrough;
        internal bool AudioDone, VideoStarted, VideoDone;

        internal void StartAt(long target)
        {
            Decoder.Start(target);
            DecodedThrough = Start + target;
            Audio.Clear();
            AudioDone = VideoStarted = VideoDone = false;
        }

        public void Dispose()
        {
            try { Decoder.Dispose(); }
            finally { lease?.Dispose(); }
        }
    }

    private readonly record struct BufferedFrame(int Chapter, int Slot, Dav1dDecoder.Frame Frame);

    private sealed class AudioBuffer
    {
        private readonly short[] _samples = new short[2 * AudioCapacity];
        private int _head;
        internal int Count { get; private set; }

        internal void Clear() => _head = Count = 0;

        internal void Write(ReadOnlySpan<short> samples)
        {
            int start = ((_head + Count) % AudioCapacity) * 2;
            int first = Math.Min(samples.Length, _samples.Length - start);
            samples[..first].CopyTo(_samples.AsSpan(start));
            samples[first..].CopyTo(_samples);
            Count += samples.Length / 2;
        }

        internal int Read(Span<short> output, int requested)
        {
            int count = Math.Min(Count, requested);
            if (!output.IsEmpty)
            {
                int start = 2 * _head;
                int first = Math.Min(2 * count, _samples.Length - start);
                _samples.AsSpan(start, first).CopyTo(output);
                _samples.AsSpan(0, 2 * count - first).CopyTo(output[first..]);
            }
            _head = (_head + count) % AudioCapacity;
            Count -= count;
            return count;
        }
    }
}
