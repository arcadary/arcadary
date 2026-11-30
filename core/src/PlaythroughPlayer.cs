using System.Buffers;

namespace Arcadary.Core;

public sealed record PlaythroughFrame(int Width, int Height, long Sequence, double Timestamp, ReadOnlyMemory<byte> Rgba);

public sealed class PlaythroughPlayer : IDisposable
{
    public const int SampleRate = OpusChapterDecoder.SampleRate;
    private const int AudioTarget = SampleRate / 2;
    private const int AudioCapacity = AudioTarget + OpusChapterDecoder.MaxPacketFrames;
    private const int VideoCapacity = 5;
    private readonly string _dav1dPath;
    private readonly Func<int, CancellationToken, Task<string>> _provider;
    private readonly Task<string>?[] _files;
    private readonly long?[] _lengths;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _worker;
    private CancellationTokenSource? _work;
    private BufferedChapter? _active, _next;
    private PlaythroughFrame? _frame;
    private byte[]? _frameBytes;
    private long _position, _target, _sequence;
    private double? _duration;
    private int _chapterIndex;
    private string? _error;
    private bool _playing, _ended, _seeking, _hasRequest, _disposed;

    public PlaythroughPlayer(string dav1dPath, IReadOnlyList<NesCatalogChapter> chapters,
        Func<int, CancellationToken, Task<string>> chapterFileProvider)
    {
        ArgumentException.ThrowIfNullOrEmpty(dav1dPath);
        ArgumentNullException.ThrowIfNull(chapters);
        ArgumentNullException.ThrowIfNull(chapterFileProvider);
        if (chapters.Count == 0)
            throw new ArgumentException("A playthrough needs at least one chapter.", nameof(chapters));

        _dav1dPath = dav1dPath;
        _provider = chapterFileProvider;
        Chapters = Array.AsReadOnly(chapters.ToArray());
        _files = new Task<string>?[Chapters.Count];
        _lengths = new long?[Chapters.Count];
        _worker = Task.Run(DecodeAsync);
    }

    public IReadOnlyList<NesCatalogChapter> Chapters { get; }
    public double Position { get { lock (_gate) return Seconds(_position); } }
    public double? Duration { get { lock (_gate) return _duration; } }
    public int ChapterIndex { get { lock (_gate) return _chapterIndex; } }
    public bool IsPlaying { get { lock (_gate) return _playing; } }
    public bool IsEnded { get { lock (_gate) return _ended; } }
    public bool IsBuffering
    {
        get
        {
            lock (_gate)
                return !_disposed && !_ended && _error is null && (_seeking || (_playing && _active?.Audio.Count is null or 0));
        }
    }
    public string? Error { get { lock (_gate) return _error; } }

    // Upload the RGBA bytes before the next call that advances or clears CurrentFrame.
    public PlaythroughFrame? CurrentFrame
    {
        get
        {
            lock (_gate)
            {
                if (_active is { } chapter)
                    PresentFrames(chapter);
                return _frame;
            }
        }
    }

    public void Play()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_error is not null || _ended)
                return;
            _playing = true;
            if (_active is null && !_seeking)
                RequestSeek(_position);
        }
    }

    public void Pause()
    {
        lock (_gate) _playing = false;
    }

    public void Seek(double seconds)
    {
        lock (_gate) RequestSeek(ToFrames(seconds));
    }

    public void SeekBy(double delta)
    {
        lock (_gate) RequestSeek(ToFrames(Seconds(_seeking ? _target : _position) + delta));
    }

    private void RequestSeek(long target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _work?.Cancel();
        _target = _duration is { } duration ? Math.Min(target, ToFrames(duration)) : target;
        _hasRequest = _seeking = true;
        _ended = false;
        _error = null;
        _active = _next = null;
        ClearFrame();
        Wake();
    }

    // Returns the number of media frames copied. Each frame is two interleaved samples.
    // The destination is always filled, with silence wherever playable PCM is unavailable.
    public int ReadAudio(Span<short> stereoInterleaved)
    {
        stereoInterleaved.Clear();
        lock (_gate)
        {
            if (!_playing || _seeking || _disposed)
                return 0;
            int written = 0;
            while (_active is { } chapter)
            {
                int count = chapter.Audio.Read(stereoInterleaved[(2 * written)..]);
                written += count;
                _position += count;
                PresentFrames(chapter);
                if (!chapter.AudioDone || chapter.Audio.Count != 0)
                    break;

                if (_next is { } next)
                {
                    next.Start = _position;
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

    private void PresentFrames(BufferedChapter chapter)
    {
        long timestamp = WebmChapter.ToNanoseconds(_position - chapter.Start);
        while (chapter.Video.TryPeek(out var frame) && frame.Timestamp <= timestamp)
        {
            chapter.Video.Dequeue();
            ClearFrame();
            _frameBytes = frame.Pixels;
            _frame = new PlaythroughFrame(frame.Width, frame.Height, ++_sequence,
                Seconds(chapter.Start) + frame.Timestamp / 1_000_000_000.0,
                frame.Pixels.AsMemory(0, frame.Width * frame.Height * 4));
            Wake();
        }
    }

    private void ClearFrame()
    {
        if (_frameBytes is not null)
            ArrayPool<byte>.Shared.Return(_frameBytes);
        _frame = null;
        _frameBytes = null;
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
                        _error = ex.Message;
                        _playing = _seeking = false;
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    _work = null;
                    work.Dispose();
                    if (_disposed || _hasRequest)
                        Wake();
                }
            }
        }
    }

    private async Task DecodeFromAsync(long target, CancellationToken token)
    {
        var resolved = await ResolveAsync(target, token).ConfigureAwait(false);
        var current = resolved.Chapter;
        if (current is null)
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                _position = resolved.End;
                _chapterIndex = Chapters.Count - 1;
                EndPlayback();
            }
            return;
        }

        BufferedChapter? next = null;
        try
        {
            Task<string>? nextFile = Prefetch(current.Index);
            Exception? nextError = null;
            current.Decoder.Start(_dav1dPath, target - current.Start);
            Prime(current, token);
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                _active = current;
                _position = target;
                _chapterIndex = current.Index;
                _seeking = false;
            }

            while (true)
            {
                token.ThrowIfCancellationRequested();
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
                    Release(current);
                    current = next!;
                    next = null;
                    nextFile = Prefetch(current.Index);
                    nextError = null;
                    continue;
                }

                bool fed = Feed(current, token);
                if (nextFile is { IsCompleted: true } ready && !fed)
                {
                    nextFile = null;
                    try
                    {
                        next = new BufferedChapter(current.Index + 1, 0, new WebmChapter(ready.GetAwaiter().GetResult(), token));
                        next.Decoder.Start(_dav1dPath, 0);
                        Prime(next, token);
                        lock (_gate)
                        {
                            token.ThrowIfCancellationRequested();
                            _next = next;
                        }
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        nextError = ex;
                        if (next is not null)
                            Release(next);
                        next = null;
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
            lock (_gate)
            {
                if (_active == current || _active == next)
                    _active = null;
                if (_next == next)
                    _next = null;
            }
            Release(current);
            if (next is not null)
                Release(next);
        }
    }

    private async Task<(BufferedChapter? Chapter, long End)> ResolveAsync(long target, CancellationToken token)
    {
        long start = 0;
        for (int index = 0; index < Chapters.Count; index++)
        {
            long offset = target - start;
            if (_lengths[index] is { } known && offset >= known)
            {
                start += known;
                continue;
            }

            string path = await RequestFile(index).WaitAsync(token).ConfigureAwait(false);
            var decoder = new WebmChapter(path, token);
            try
            {
                if (offset > 0 && _lengths[index] is null)
                {
                    var (frames, complete) = decoder.Measure(offset);
                    if (complete)
                    {
                        RememberLength(index, frames);
                        if (offset >= frames)
                        {
                            decoder.Dispose();
                            start += frames;
                            continue;
                        }
                    }
                }
                return (new BufferedChapter(index, start, decoder), 0);
            }
            catch
            {
                decoder.Dispose();
                throw;
            }
        }
        return (null, start);
    }

    private Task<string>? Prefetch(int current) => current + 1 < Chapters.Count ? RequestFile(current + 1) : null;

    private Task<string> RequestFile(int index)
    {
        if (_files[index] is { } existing && (!existing.IsCompleted || existing.IsCompletedSuccessfully))
            return existing;

        CancellationToken token = _lifetime.Token;
        var path = Task.Run(() => _provider(index, token), token);
        _files[index] = path;
        _ = path.ContinueWith(completed =>
        {
            _ = completed.Exception;
            lock (_gate)
            {
                if (!_disposed)
                    Wake();
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return path;
    }

    private void Prime(BufferedChapter chapter, CancellationToken token)
    {
        while (Feed(chapter, token)) { }
    }

    private bool Feed(BufferedChapter chapter, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool audio, video;
        lock (_gate)
        {
            audio = !chapter.AudioDone && chapter.Audio.Count < AudioTarget;
            video = !chapter.VideoDone && chapter.Video.Count < VideoCapacity;
        }
        if (audio)
        {
            bool read = chapter.Decoder.TryReadAudio(out var samples);
            lock (_gate)
            {
                if (read)
                    chapter.Audio.Write(samples);
                else
                {
                    RememberLength(chapter.Index, chapter.Decoder.AudioPosition);
                    chapter.AudioDone = true;
                }
            }
        }
        if (video)
        {
            bool read = chapter.Decoder.TryReadFrame(token, out var frame);
            if (!read)
            {
                chapter.VideoDone = true;
            }
            else
            {
                byte[] pixels = ArrayPool<byte>.Shared.Rent(frame.Rgba.Length);
                frame.Rgba.Span.CopyTo(pixels);
                lock (_gate)
                    chapter.Video.Enqueue(new BufferedFrame(frame.Timestamp, frame.Width, frame.Height, pixels));
            }
        }
        return audio || video;
    }

    private void RememberLength(int index, long frames)
    {
        if (frames <= 0)
            throw new InvalidDataException("WebM chapter contains no playable audio.");
        if (_lengths[index] == frames)
            return;
        _lengths[index] = frames;
        if (Array.IndexOf(_lengths, null) < 0)
            lock (_gate) _duration = Seconds(_lengths.Sum(value => value!.Value));
    }

    private void Release(BufferedChapter chapter)
    {
        lock (_gate)
        {
            while (chapter.Video.TryDequeue(out var frame))
                ArrayPool<byte>.Shared.Return(frame.Pixels);
        }
        chapter.Decoder.Dispose();
    }

    private void Wake()
    {
        if (_wake.CurrentCount == 0)
            _wake.Release();
    }

    private static long ToFrames(double seconds)
    {
        if (double.IsNaN(seconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        double frames = Math.Round(seconds * SampleRate);
        return frames >= long.MaxValue ? long.MaxValue : (long)Math.Max(0, frames);
    }

    private static double Seconds(long frames) => frames / (double)SampleRate;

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
        try { _lifetime.Cancel(); }
        finally
        {
            _worker.GetAwaiter().GetResult();
            _lifetime.Dispose();
            _wake.Dispose();
        }
    }

    private sealed class BufferedChapter(int index, long start, WebmChapter decoder)
    {
        internal readonly int Index = index;
        internal long Start = start;
        internal readonly WebmChapter Decoder = decoder;
        internal readonly AudioBuffer Audio = new();
        internal readonly Queue<BufferedFrame> Video = new(VideoCapacity);
        internal bool AudioDone, VideoDone;
    }

    private readonly record struct BufferedFrame(long Timestamp, int Width, int Height, byte[] Pixels);

    private sealed class AudioBuffer
    {
        private readonly short[] _samples = new short[2 * AudioCapacity];
        private int _head;
        internal int Count { get; private set; }

        internal void Write(ReadOnlySpan<short> samples)
        {
            int start = ((_head + Count) % AudioCapacity) * 2;
            int first = Math.Min(samples.Length, _samples.Length - start);
            samples[..first].CopyTo(_samples.AsSpan(start));
            samples[first..].CopyTo(_samples);
            Count += samples.Length / 2;
        }

        internal int Read(Span<short> output)
        {
            int count = Math.Min(Count, output.Length / 2);
            int start = 2 * _head;
            int first = Math.Min(2 * count, _samples.Length - start);
            _samples.AsSpan(start, first).CopyTo(output);
            _samples.AsSpan(0, 2 * count - first).CopyTo(output[first..]);
            _head = (_head + count) % AudioCapacity;
            Count -= count;
            return count;
        }
    }
}
