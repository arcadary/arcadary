namespace Arcadary.Core;

/// <summary>A game position held in memory. Start the same file with the same emulator core to play from it.</summary>
public sealed class NesSavepoint : IDisposable
{
    private NesSession? _liveAmigaSession;

    internal NesSavepoint(string fileSha1, byte[] coreHash, byte[] state, NesResumePicture picture, NesButtons? finalInput) =>
        (FileSha1, CoreHash, State, Picture, FinalInput) = (fileSha1, coreHash, state, picture, finalInput);

    internal NesSavepoint(string fileSha1, byte[] coreHash, NesResumePicture picture, NesSession liveAmigaSession)
        : this(fileSha1, coreHash, [], picture, null)
    {
        _liveAmigaSession = liveAmigaSession;
        KeepsLiveAmigaSession = true;
    }

    /// <summary>The frame the game shows at this position, before it runs on.</summary>
    public NesResumePicture Picture { get; }

    internal string FileSha1 { get; }
    internal byte[] CoreHash { get; }
    internal byte[] State { get; }
    internal NesButtons? FinalInput { get; }
    internal bool KeepsLiveAmigaSession { get; }

    internal NesSession TakeLiveAmigaSession(NesSession? playing)
    {
        if (playing is null || Interlocked.CompareExchange(ref _liveAmigaSession, null, playing) != playing)
            throw new InvalidOperationException("The prepared Amiga session is no longer available.");
        return playing;
    }

    /// <summary>Discard a prepared Amiga session if playback has not claimed it.</summary>
    public void Dispose() => Interlocked.Exchange(ref _liveAmigaSession, null)?.Dispose();
}

/// <summary>Replayed frames out of the target. SecondsLeft stays null until the replay speed has been measured.</summary>
public readonly record struct NesSavepointProgress(int Frame, int TargetFrame, double? SecondsLeft)
{
    private static readonly TimeSpan Measurement = TimeSpan.FromSeconds(1);

    public double Fraction => TargetFrame > 0 ? (double)Frame / TargetFrame : 1;

    internal static NesSavepointProgress At(int frame, int target, TimeSpan elapsed) => new(frame, target,
        frame > 0 && elapsed >= Measurement ? (target - frame) * elapsed.TotalSeconds / frame : null);
}

public enum NesSavepointFailure { Unavailable, CoreMismatch, GameMismatch, Failed, MissingAmigaDisks, AmigaFirmware }

/// <summary>A savepoint could not be created. The message can be shown to the player.</summary>
public sealed class NesSavepointException : Exception
{
    internal NesSavepointException(NesSavepointFailure failure, Exception? inner = null) : base(failure switch
    {
        NesSavepointFailure.Unavailable => "The recording for this playthrough isn't available right now.",
        NesSavepointFailure.CoreMismatch => "The recording was made with a different emulator, so the savepoint couldn't be created.",
        NesSavepointFailure.GameMismatch => "This copy of the game doesn't match the recording, so the savepoint couldn't be created.",
        NesSavepointFailure.MissingAmigaDisks => "Add the exact Amiga disks used by this recording before playing.",
        NesSavepointFailure.AmigaFirmware when inner is AmigaFirmwareException => inner.Message,
        _ => "The savepoint couldn't be created.",
    }, inner) => Failure = failure;

    public NesSavepointFailure Failure { get; }
}
