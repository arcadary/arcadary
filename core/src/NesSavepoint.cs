namespace Arcadary.Core;

/// <summary>Native replay data and the recorded input held while the emulator restores its capture frame.</summary>
internal sealed record N64ReplayCheckpoint(byte[] CoreHash, byte[] State, NesButtons Buttons, GamepadAxes Axes);

/// <summary>A game position held in memory. Start the same file with the same emulator core to play from it.</summary>
public sealed class NesSavepoint : IDisposable
{
    private NesSession? _liveSession;

    internal NesSavepoint(string fileSha1, byte[] coreHash, byte[] state, NesResumePicture picture, NesButtons? finalInput,
        NesButtons? primeInput = null, NesAmigaRecordingSetup? amigaSetup = null, IReadOnlyDictionary<string, string>? amigaActions = null,
        IReadOnlyList<byte[]>? amigaDisks = null, int amigaDiskInDf0 = 1, NesButtons amigaShoulders = NesButtons.None) =>
        (FileSha1, CoreHash, State, Picture, FinalInput, PrimeInput, AmigaSetup, AmigaActions, AmigaDisks, AmigaDiskInDf0, AmigaShoulders) =
        (fileSha1, coreHash, state, picture, finalInput, primeInput, amigaSetup, amigaActions, amigaDisks, amigaDiskInDf0, amigaShoulders);

    internal NesSavepoint(string fileSha1, byte[] coreHash, NesResumePicture picture, NesSession liveSession)
        : this(fileSha1, coreHash, [], picture, null)
    {
        _liveSession = liveSession;
        KeepsLiveSession = true;
    }

    /// <summary>The frame the game shows at this position, before it runs on.</summary>
    public NesResumePicture Picture { get; }

    internal string FileSha1 { get; }
    internal byte[] CoreHash { get; }
    internal byte[] State { get; }
    /// <summary>bsnes: the state is one frame early; loading runs the final frame with this input.</summary>
    internal NesButtons? FinalInput { get; }
    /// <summary>PUAE: the input of the captured frame, which loading runs before restoring the state.</summary>
    internal NesButtons? PrimeInput { get; }
    /// <summary>Amiga: the recording's Kickstart, disks and drives, and its button actions, for the play session.</summary>
    internal NesAmigaRecordingSetup? AmigaSetup { get; }
    internal IReadOnlyDictionary<string, string>? AmigaActions { get; }
    /// <summary>Amiga: the disks in slot order as the replay had written them. The state does not hold disk contents.</summary>
    internal IReadOnlyList<byte[]>? AmigaDisks { get; }
    /// <summary>Amiga: the disk in DF0 when the state was captured. The state does not change it.</summary>
    internal int AmigaDiskInDf0 { get; }
    /// <summary>Amiga: the shoulder buttons the recording held then, so holding one on does not change the disk again.</summary>
    internal NesButtons AmigaShoulders { get; }

    internal bool KeepsLiveSession { get; }

    internal NesSession TakeLiveSession(NesSession? playing)
    {
        if (playing is null || Interlocked.CompareExchange(ref _liveSession, null, playing) != playing)
            throw new InvalidOperationException("The prepared game session is no longer available.");
        return playing;
    }

    /// <summary>Discard a prepared game session if playback has not claimed it.</summary>
    public void Dispose() => Interlocked.Exchange(ref _liveSession, null)?.Dispose();
}

/// <summary>Replayed frames out of the target. SecondsLeft stays null until the replay speed has been measured.</summary>
public readonly record struct NesSavepointProgress(int Frame, int TargetFrame, double? SecondsLeft)
{
    private static readonly TimeSpan Measurement = TimeSpan.FromSeconds(1);

    public double Fraction => TargetFrame > 0 ? (double)Frame / TargetFrame : 1;

    internal static NesSavepointProgress At(int frame, int target, TimeSpan elapsed) => new(frame, target,
        frame > 0 && elapsed >= Measurement ? (target - frame) * elapsed.TotalSeconds / frame : null);
}

public enum NesSavepointFailure { Unavailable, CoreMismatch, GameMismatch, ReplayMismatch, Failed, MissingAmigaDisks, AmigaFirmware }

/// <summary>A savepoint could not be created. The message can be shown to the player.</summary>
public sealed class NesSavepointException : Exception
{
    internal NesSavepointException(NesSavepointFailure failure, Exception? inner = null) : base(failure switch
    {
        NesSavepointFailure.Unavailable => "The recording for this playthrough isn't available right now.",
        NesSavepointFailure.CoreMismatch => "The recording was made with a different emulator, so the savepoint couldn't be created.",
        NesSavepointFailure.GameMismatch => "This copy of the game doesn't match the recording, so the savepoint couldn't be created.",
        NesSavepointFailure.ReplayMismatch when inner is NesRecordingMismatch mismatch =>
            $"The replay stopped matching the video at check {mismatch.Checkpoint + 1} of {mismatch.Checkpoints}, so you can't play from here.",
        NesSavepointFailure.ReplayMismatch => "The replay stopped matching the video, so you can't play from here.",
        NesSavepointFailure.MissingAmigaDisks => "Add the exact Amiga disks used by this recording before playing.",
        NesSavepointFailure.AmigaFirmware when inner is AmigaFirmwareException => inner.Message,
        _ => "The savepoint couldn't be created.",
    }, inner) => Failure = failure;

    public NesSavepointFailure Failure { get; }
}
