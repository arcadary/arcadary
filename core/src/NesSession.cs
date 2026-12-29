using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace Arcadary.Core;

[Flags]
public enum NesButtons : ushort
{
    None = 0,
    B = 1 << 0,
    Y = 1 << 1,
    Select = 1 << 2,
    Start = 1 << 3,
    Up = 1 << 4,
    Down = 1 << 5,
    Left = 1 << 6,
    Right = 1 << 7,
    A = 1 << 8,
    X = 1 << 9,
    L = 1 << 10,
    R = 1 << 11,
    L2 = 1 << 12,
    R2 = 1 << 13,
    L3 = 1 << 14,
    R3 = 1 << 15,
    AtariReset = 1 << 9,
    AtariLeftDifficultyB = 1 << 10,
    AtariRightDifficultyB = 1 << 11,
    TiaLeftDifficultyA = 1 << 10,
    TiaLeftDifficultyB = 1 << 11,
    TiaRightDifficultyA = 1 << 12,
    TiaRightDifficultyB = 1 << 13,
    TiaColour = 1 << 14,
    TiaBlackAndWhite = 1 << 15,
}

/// <summary>Video and audio buffers are valid until the next session call.</summary>
public readonly record struct NesFrame(ReadOnlyMemory<byte> Rgba, int Width, int Height, ReadOnlyMemory<short> StereoPcm);

public readonly record struct ZapperInput(short X, short Y, bool Trigger);

public readonly record struct GamepadAxes(short StickX, short StickY, short CStickX, short CStickY,
    short LeftTrigger = 0, short RightTrigger = 0)
{
    // Libretro analog indices 0 and 1 are sticks. Index 2 uses RetroPad button IDs.
    internal short Read(uint index, uint id) => (index, id) switch
    {
        (0, 0) => StickX,
        (0, 1) => StickY,
        (1, 0) => CStickX,
        (1, 1) => CStickY,
        (2, 12) => LeftTrigger,
        (2, 13) => RightTrigger,
        _ => 0,
    };
}

public readonly record struct NesResumePicture(ReadOnlyMemory<byte> Rgba, int Width, int Height);

/// <summary>A single game running in-process. Use and dispose on the thread that starts it.</summary>
public sealed unsafe class NesSession : IDisposable
{
    private const int MaxSaveBytes = 16 * 1024 * 1024;
    private const int MaxN64StateBytes = 32 * 1024 * 1024;
    private const int MaxDreamcastStateBytes = 64 * 1024 * 1024;
    // Resume files store a signature and three SHA-256 hashes before the core state.
    private const int StateSignatureBytes = 4;
    private const int StateCoreHashOffset = StateSignatureBytes;
    private const int StateBatteryHashOffset = StateCoreHashOffset + SHA256.HashSizeInBytes;
    private const int StatePayloadHashOffset = StateBatteryHashOffset + SHA256.HashSizeInBytes;
    private const int StateHeaderBytes = StatePayloadHashOffset + SHA256.HashSizeInBytes;
    private const int PictureWidthOffset = SHA256.HashSizeInBytes;
    private const int PictureHeightOffset = PictureWidthOffset + sizeof(int);
    private const int PictureHeaderBytes = PictureHeightOffset + sizeof(int);
    internal const int MaxFrameDimension = 1024;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Libretro _core;
    private readonly ResumeSave _save;
    private readonly Action<NesSession, bool> _onClosed;
    private readonly byte[] _coreHash;
    // A replay skips picture conversion, sound and save files. It keeps the core's own pixels for checkpoints.
    private bool _replay;
    private readonly string? _workingDisk;
    private readonly uint _c64StartKey, _c64SelectKey;
    private readonly HashSet<uint> _c64KeysDown = [];
    private byte[]? _lastDisk;
    private int _c64StartFrames, _c64SelectFrames;
    private bool _c64StartHeld, _c64SelectHeld;
    // Frames a tapped start key stays down: the playthrough tools' TAP, so recordings replay exactly.
    private const int C64KeyTapFrames = 5;
    private byte[] _lastBattery;
    private int _framesSinceBatteryCheck;
    private bool _disposed, _badFrame, _holdBattery, _hasRun;
    private NesButtons _player1, _player2;
    private NesButtons _recordedShoulders;
    private GamepadAxes _player1Axes, _player2Axes;
    private byte[] _rgba = [], _raw = [];
    private readonly short[] _pcm = new short[32 * 1024];
    private int _width, _height, _samples;

    public double FramesPerSecond { get; private set; }
    public double SampleRate { get; private set; }
    public float AspectRatio { get; private set; }
    public GameSystem System { get; }
    public N64PadBindings N64Bindings { get; }
    public SnesPadBindings SnesBindings { get; }
    public GamepadBindings Gamepad { get; }
    public bool UsesZapper { get; }
    internal bool IsN64RecordingReplay => System == GameSystem.N64 && _replay;
    internal ReadOnlySpan<byte> CoreHash => _coreHash;
    internal bool SupportsN64ReplayCheckpoints => IsN64RecordingReplay && _core.HasN64ReplayCheckpoints;
    private readonly IReadOnlyList<AmigaWorkingDisk> _extraDisks;
    private LiveReplayWorker? _liveReplayWorker;
    private bool UsesLiveReplayWorker => _liveReplayWorker is not null && Environment.CurrentManagedThreadId != _thread;
    // An Amiga savepoint session plays on the recording's disks: its writes stay in the session's private copies.
    private bool _isolatedDisks;
    internal bool UsesExtraDisk(string hash) => _extraDisks.Any(disk => disk.Hash == hash);
    public int AmigaDiskCount => System == GameSystem.Amiga ? _extraDisks.Count + 1 : 0;
    /// <summary>Whether an Amiga drive motor runs or an emulated C64 drive reads or writes.</summary>
    public bool DiskActive { get; internal set; }
    public bool RightStickKeyboard { get; }
    public NesButtons MappedButtons { get; }
    public int AmigaDriveCount { get; }
    public int DiskInDf0 { get; private set; } = 1;
    public bool CanChangeDisk => AmigaDiskCount > AmigaDriveCount;

    /// <summary>The disks that can go into DF0, in the order L1 and R1 cycle through them. PUAE moves a disk out of its
    /// other drive if it is inserted in DF0, so disks mounted in DF1 to DF3 are left out.</summary>
    public int[] ChangeableDisks() => Enumerable.Range(1, AmigaDiskCount)
        .Where(number => number == 1 || number > AmigaDriveCount).ToArray();

    /// <summary>The disk L1 (<paramref name="step"/> -1) or R1 (+1) inserts into DF0.</summary>
    public int NextDisk(int step)
    {
        int[] disks = ChangeableDisks();
        int next = Array.IndexOf(disks, DiskInDf0) + step;
        return disks[(next % disks.Length + disks.Length) % disks.Length];
    }

    public void InsertAmigaDisk(int number)
    {
        if (!CanChangeDisk || number < 1 || number > AmigaDiskCount || (number > 1 && number <= AmigaDriveCount))
            throw new ArgumentOutOfRangeException(nameof(number));
        EnsureUsable();
        if (number == DiskInDf0) return;
        _core.ChangeDisk(number);
        DiskInDf0 = number;
    }

    public bool SupportsResumeState => System is not (GameSystem.Amiga or GameSystem.Arcade);
    // VICE snapshots and BlastEm's VDP FIFO can produce different state sizes between launches.
    private bool HasVariableResumeSize => System is GameSystem.C64 or GameSystem.MegaDrive or GameSystem.Dreamcast;
    public bool HasC64SelectKey => _c64SelectKey != 0;
    internal ZapperInput Zapper { get; private set; }
    public bool ShutdownRequested { get; internal set; }
    internal int PixelFormat { get; set; }
    internal string CoreName => _core.Name;
    internal bool IsC64Replay { get; }
    internal bool IsAmigaRecordingReplay { get; }
    internal string CoreVersion => _core.Version;

    public static bool UsesZapperWith(GameSystem system, IReadOnlyDictionary<string, string>? inputOverrides) =>
        system == GameSystem.Nes && inputOverrides?.GetValueOrDefault("controller_port_2") == "zapper";

    internal NesSession(string library, string gamePath, byte[]? image, string savePrefix, string saveDirectory,
        string cartridgeCache, Action<NesSession, bool> onClosed, IReadOnlyDictionary<string, string>? inputOverrides, bool replay = false,
        GameSystem system = GameSystem.Nes, string? workingDisk = null, bool replayC64Recording = false,
        AmigaDisk.LaunchProfile? amigaProfile = null, IReadOnlyList<AmigaWorkingDisk>? extraDisks = null,
        int driveCount = 1)
    {
        System = system;
        _extraDisks = extraDisks ?? [];
        AmigaDriveCount = driveCount;
        IsC64Replay = replayC64Recording;
        IsAmigaRecordingReplay = replay && system == GameSystem.Amiga;
        N64Bindings = new(system == GameSystem.N64 ? inputOverrides : null);
        SnesBindings = new(inputOverrides);
        Gamepad = new(system, inputOverrides, system == GameSystem.Arcade ? Path.GetFileNameWithoutExtension(gamePath) : null);
        UsesZapper = UsesZapperWith(system, inputOverrides);
        var c64 = C64LaunchSettings.From(system == GameSystem.C64 ? inputOverrides : null);
        RightStickKeyboard = !Gamepad.Replaces(PadButton.R3) && (system == GameSystem.C64 ? c64.Bindings.RightStickKeyboard
            : amigaProfile?.Bindings.Options["puae_mapper_r3"] == "TOGGLE_VKBD");
        MappedButtons = system == GameSystem.C64 ? c64.Bindings.Enabled : amigaProfile?.Bindings.Enabled ?? NesButtons.None;
        _workingDisk = workingDisk;
        _c64StartKey = c64.StartKey;
        _c64SelectKey = c64.SelectKey;
        _lastDisk = workingDisk is null ? null : WritableDisk.Read(workingDisk);
        library = Path.GetFullPath(library);
        try
        {
            using var file = File.OpenRead(library);
            _coreHash = SHA256.HashData(file);
            // Keep the existing snapshot identity when only the Select key or button actions change.
            if (system == GameSystem.C64)
            {
                string key = $"{c64.Model};{c64.JoystickPort};{c64.StartKey}";
                // Only a disk whose drive setting differs from the default for live play or replay gets a new key, so existing saves stay compatible.
                bool drive = c64.EmulatesDrive(IsC64Replay);
                if (workingDisk is not null && drive == IsC64Replay)
                    key += drive ? ";true-drive" : ";no-true-drive";
                _coreHash = SHA256.HashData([.. _coreHash, .. Encoding.UTF8.GetBytes(key)]);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw EmulatorLoadException.For(System, $"Could not read the {System.CoreName()} core library.", error);
        }
        _save = new ResumeSave(savePrefix, workingDisk is null ? ".srm" : Path.GetExtension(workingDisk));
        _onClosed = onClosed;
        _replay = _holdBattery = replay;
        Directory.CreateDirectory(saveDirectory);
        var coreOverrides = IsN64RecordingReplay ? null : inputOverrides;
        _core = new Libretro(this, library, gamePath, image, saveDirectory, cartridgeCache, coreOverrides, c64, amigaProfile);
        try
        {
            if (FramesPerSecond == 0 || ShutdownRequested)
                throw EmulatorLoadException.For(System, $"{System.CoreName()} did not start with usable audio and video timing.");
            if (!replay)
                _save.Recover();
            var ram = SaveRam();
            // A recording starts with empty battery RAM.
            if (!replay && !ram.IsEmpty && ReadSave(_save.Battery, ram.Length) is { } saved)
                saved.AsSpan().CopyTo(ram);
            _lastBattery = ram.ToArray();
        }
        catch
        {
            _core.Dispose();
            throw;
        }
    }

    public N64StickRouting GetStickRouting()
    {
        if (N64Bindings.Sticks is not { } sticks) return default;
        if (UsesLiveReplayWorker)
            return _liveReplayWorker!.Run(GetStickRouting);
        EnsureUsable();
        // RETRO_MEMORY_SYSTEM_RAM is read only here and used synchronously between emulated frames.
        const uint systemRam = 2;
        byte* ram = (byte*)_core.MemoryData(systemRam);
        nuint size = _core.MemorySize(systemRam);
        return sticks.Resolve(ram == null ? [] : new ReadOnlySpan<byte>(ram, (int)Math.Min(size, 0x800000u)));
    }

    public NesFrame Step(NesButtons player1 = NesButtons.None, NesButtons player2 = NesButtons.None, ZapperInput zapper = default,
        GamepadAxes player1Axes = default, GamepadAxes player2Axes = default)
    {
        if (UsesLiveReplayWorker)
            return _liveReplayWorker!.Run(() => Step(player1, player2, zapper, player1Axes, player2Axes));
        return StepCore(player1, player2, zapper, player1Axes, player2Axes, null, out _);
    }

    private NesFrame StepCore(NesButtons player1, NesButtons player2, ZapperInput zapper,
        GamepadAxes player1Axes, GamepadAxes player2Axes, byte[]? checkpoint, out bool captured)
    {
        EnsureUsable();
        if (ShutdownRequested)
            throw new InvalidOperationException($"{System.CoreName()} requested shutdown.");
        Zapper = zapper;
        if (_replay && IsAmigaRecordingReplay && CanChangeDisk)
            player1 = ChangeRecordedDisk(player1);
        _player1 = HasC64SelectKey ? player1 & ~NesButtons.Select : player1;
        _player2 = player2;
        _player1Axes = player1Axes;
        _player2Axes = player2Axes;
        _samples = 0;
        _badFrame = false;
        if (System == GameSystem.C64)
        {
            UpdateC64Tap(_c64StartKey, (player1 & NesButtons.Start) != 0, ref _c64StartFrames, ref _c64StartHeld);
            UpdateC64Tap(_c64SelectKey, (player1 & NesButtons.Select) != 0, ref _c64SelectFrames, ref _c64SelectHeld);
        }
        captured = false;
        if (checkpoint is null)
            _core.Run();
        else
            captured = _core.RunWithN64Checkpoint(checkpoint);
        if (System == GameSystem.C64 && !IsC64Replay)
        {
            FinishC64Tap(_c64StartKey, ref _c64StartFrames);
            FinishC64Tap(_c64SelectKey, ref _c64SelectFrames);
        }
        _hasRun = true;
        if (_badFrame)
            throw new InvalidDataException($"{System.CoreName()} supplied an unsupported audio or video buffer.");
        if (++_framesSinceBatteryCheck >= FramesPerSecond * 5)
        {
            if (_workingDisk is null) FlushBattery();
            else FlushDisk();
            _framesSinceBatteryCheck = 0;
        }
        return new NesFrame(_rgba, _width, _height, _pcm.AsMemory(0, _samples));
    }

    // Live play turns an L1 or R1 press into a disk change in DF0 before the next frame, and the game never sees the
    // button. A recording of a set with changeable disks replays its shoulder presses the same way.
    private NesButtons ChangeRecordedDisk(NesButtons buttons)
    {
        var shoulders = buttons & (NesButtons.L | NesButtons.R);
        var pressed = shoulders & ~_recordedShoulders;
        _recordedShoulders = shoulders;
        if ((pressed & NesButtons.L) != 0)
            InsertAmigaDisk(NextDisk(-1));
        if ((pressed & NesButtons.R) != 0)
            InsertAmigaDisk(NextDisk(1));
        return buttons & ~(NesButtons.L | NesButtons.R);
    }

    public void Reset()
    {
        if (UsesLiveReplayWorker)
        {
            _liveReplayWorker!.Run(() => { Reset(); return true; });
            return;
        }
        EnsureUsable();
        FlushBattery();
        _core.Reset();
    }

    private void UpdateC64Tap(uint key, bool held, ref int remaining, ref bool wasHeld)
    {
        if (key == 0)
            return;
        if (IsC64Replay)
        {
            // The recording taps on release and releases the key before the sixth frame.
            if (remaining > 0)
            {
                if (--remaining == 0)
                    _core.Key(key, false);
            }
            else if (wasHeld && !held)
            {
                remaining = C64KeyTapFrames;
                _core.Key(key, true);
            }
            wasHeld = held;
        }
        else if (held)
            PressC64Tap(key, ref remaining);
    }

    private void PressC64Tap(uint key, ref int remaining)
    {
        bool pressed = C64KeyTapped(key) || _c64KeysDown.Contains(key);
        remaining = Math.Max(1, (int)Math.Ceiling(FramesPerSecond / 10));
        if (!pressed)
            _core.Key(key, true);
    }

    private void FinishC64Tap(uint key, ref int remaining)
    {
        if (remaining > 0 && --remaining == 0 && !C64KeyTapped(key) && !_c64KeysDown.Contains(key))
            _core.Key(key, false);
    }

    private bool C64KeyTapped(uint key) =>
        (key == _c64StartKey && _c64StartFrames > 0) || (key == _c64SelectKey && _c64SelectFrames > 0);

    public void SetC64Key(uint key, bool pressed)
    {
        if (System != GameSystem.C64 || key == 0)
            return;
        EnsureUsable();
        bool changed = pressed ? _c64KeysDown.Add(key) : _c64KeysDown.Remove(key);
        if (changed && !C64KeyTapped(key))
            _core.Key(key, pressed);
    }

    public void ReleaseC64Keys()
    {
        if (System != GameSystem.C64)
            return;
        EnsureUsable();
        if (_c64StartFrames > 0)
            _c64KeysDown.Add(_c64StartKey);
        if (_c64SelectFrames > 0)
            _c64KeysDown.Add(_c64SelectKey);
        foreach (uint key in _c64KeysDown)
            _core.Key(key, false);
        _c64KeysDown.Clear();
        _c64StartFrames = _c64SelectFrames = 0;
    }

    public bool HasResume() => HasResume(out _);

    public bool HasResume(out bool batteryChanged)
        => HasResume(out batteryChanged, out _, includePicture: false);

    public bool HasResume(out bool batteryChanged, out NesResumePicture? picture)
        => HasResume(out batteryChanged, out picture, includePicture: true);

    private bool HasResume(out bool batteryChanged, out NesResumePicture? picture, bool includePicture)
    {
        if (!SupportsResumeState)
        {
            batteryChanged = false;
            picture = null;
            return false;
        }
        if (UsesLiveReplayWorker)
        {
            var result = _liveReplayWorker!.Run(() =>
            {
                bool hasResume = HasResume(out bool changed, out var saved, includePicture);
                return (hasResume, changed, saved);
            });
            (batteryChanged, picture) = (result.changed, result.saved);
            return result.hasResume;
        }
        EnsureUsable();
        return ReadResume(out batteryChanged, out picture, includePicture) is not null;
    }

    public bool TryResume()
    {
        if (!SupportsResumeState)
            return false;
        if (UsesLiveReplayWorker)
            return _liveReplayWorker!.Run(TryResume);
        EnsureUsable();
        if (ReadResume(out _, out _, includePicture: false) is not { } bytes)
            return false;
        // Mupen64Plus-Next and Flycast initialize on the first frame. BlastEm resets the CPU on
        // its first frame, and VICE may replace a disk snapshot when autostart runs.
        if (!_hasRun && (System is GameSystem.N64 or GameSystem.Dreamcast or GameSystem.MegaDrive || _workingDisk is not null))
            Step();
        fixed (byte* state = bytes.AsSpan(ResumeHeaderBytes))
            return _core.Unserialize(state, (nuint)(bytes.Length - ResumeHeaderBytes)) != 0;
    }

    /// <summary>
    /// The core's state for a savepoint. bsnes may read the controller while it brings its processors to a common
    /// point for the state, at the start of the next frame: <paramref name="nextInput"/> is what that frame reads.
    /// </summary>
    internal byte[] CaptureState(NesButtons? nextInput = null)
    {
        EnsureUsable();
        int size = StateSize(savepoint: true);
        byte[] state = new byte[size];
        var held = _player1;
        if (nextInput is { } next)
            _player1 = next;
        try
        {
            fixed (byte* bytes = state)
            {
                if (size == 0 || _core.Serialize(bytes, (nuint)size) == 0)
                    throw new InvalidOperationException($"{System.CoreName()} did not provide a state for the savepoint.");
            }
        }
        finally { _player1 = held; }
        return state;
    }

    /// <summary>Step once with the recorded input and capture the native state needed to reproduce this step.</summary>
    internal N64ReplayCheckpoint? StepAndCaptureN64ReplayCheckpoint(NesButtons buttons, GamepadAxes axes)
    {
        EnsureUsable();
        if (!IsN64RecordingReplay)
            throw new InvalidOperationException("Checkpoint capture requires a Nintendo 64 replay.");
        nuint size = _hasRun ? _core.N64CheckpointSize() : 0;
        byte[]? state = size is > 0 and <= MaxN64StateBytes ? new byte[(int)size] : null;
        StepCore(buttons, default, default, axes, default, state, out bool captured);
        return captured ? new N64ReplayCheckpoint(_coreHash, state!, buttons, axes) : null;
    }

    /// <summary>Restore into a fresh isolated replay and verify its first usable picture after warmup.</summary>
    internal void RestoreN64ReplayCheckpoint(N64ReplayCheckpoint checkpoint, ReadOnlySpan<NesRecordingRun> warmup,
        ReadOnlySpan<byte> expectedPictureSha1)
    {
        EnsureUsable();
        if (!SupportsN64ReplayCheckpoints || _hasRun)
            throw new InvalidOperationException("Checkpoint restore requires a fresh Nintendo 64 replay with checkpoint support.");
        if (!checkpoint.CoreHash.AsSpan().SequenceEqual(_coreHash))
            throw new NesSavepointException(NesSavepointFailure.CoreMismatch);
        if (warmup.IsEmpty || expectedPictureSha1.Length != SHA1.HashSizeInBytes)
            throw new ArgumentException("A verified checkpoint needs recorded warmup inputs and an exact picture hash.");
        foreach (var run in warmup)
            if (run.Frames < 1)
                throw new ArgumentException("Each warmup run must advance the replay.", nameof(warmup));

        Step();
        _player1 = checkpoint.Buttons;
        _player1Axes = checkpoint.Axes;
        if ((nuint)checkpoint.State.Length != _core.N64CheckpointSize() ||
            !_core.RestoreN64Checkpoint(checkpoint.State) || _badFrame)
            throw new NesSavepointException(NesSavepointFailure.GameMismatch);

        foreach (var run in warmup)
            for (int step = 0; step < run.Frames; step++)
                Step(run.Buttons, player1Axes: run.Axes);
        if (!PictureSha1().AsSpan().SequenceEqual(expectedPictureSha1))
            throw new NesSavepointException(NesSavepointFailure.ReplayMismatch);
    }

    internal void AttachWorker(LiveReplayWorker worker) => _liveReplayWorker = worker;

    internal NesSavepoint HoldLiveFrame(string fileSha1, LiveReplayWorker worker)
    {
        var savepoint = new NesSavepoint(fileSha1, _coreHash, ReplayPicture(), this);
        if (System == GameSystem.N64 && _lastBattery.Length > 0)
        {
            // Keep the replay's RAM in the core. Save and Continue still compare against the player's battery file.
            _save.Recover();
            _lastBattery = ReadSave(_save.Battery, _lastBattery.Length) ?? _lastBattery;
        }
        _liveReplayWorker = worker;
        _replay = false;
        return savepoint;
    }

    /// <summary>
    /// PUAE captures an exact state only for a frame run with its capture option on: call this before the
    /// target frame, then <see cref="CreateSavepoint"/> after it.
    /// </summary>
    internal void CaptureExactStateOfNextFrame()
    {
        EnsureUsable();
        if (System == GameSystem.Amiga)
            _core.SetExactStateCapture(true);
    }

    internal NesSavepoint CreateSavepoint(string fileSha1, (byte[] State, NesButtons Input)? beforeFinalFrame,
        NesRecording? recording = null, NesButtons targetInput = NesButtons.None)
    {
        if (System != GameSystem.Amiga)
            return new(fileSha1, _coreHash, beforeFinalFrame?.State ?? CaptureState(), ReplayPicture(), beforeFinalFrame?.Input);
        if (recording?.AmigaSetup is null)
            throw new InvalidOperationException("An Amiga savepoint needs the recording's Amiga setup.");
        // The input of the captured frame is not part of PUAE's state. Loading runs one frame with it first.
        try
        {
            byte[] state = CaptureState();
            // A PUAE build without Arcadary's patch, or a failed capture, gives a state that does not resume exactly.
            if (state.AsSpan().IndexOf(ExactAmigaStateMark) < 0)
                throw new InvalidOperationException("PUAE did not capture an exact state. Play from here needs Arcadary's PUAE build.");
            return new(fileSha1, _coreHash, state, ReplayPicture(), null, targetInput,
                recording.AmigaSetup, recording.InputOverrides, [CurrentDisk(), .. _extraDisks.Select(disk => disk.Read())], DiskInDf0,
                _recordedShoulders);
        }
        finally { _core.SetExactStateCapture(false); }
    }

    // UAE's END chunk followed by the trailer of the exact capture (tools/patches/puae-exact-savestates.patch).
    private static ReadOnlySpan<byte> ExactAmigaStateMark => "END \0\0\0\bARCX"u8;

    internal NesResumePicture ReplayPicture()
    {
        EnsureUsable();
        if (_raw.Length == 0)
            throw new InvalidOperationException($"{System.CoreName()} did not provide a picture for the savepoint.");
        // A replay keeps only the core's pixels. Convert the last one so the player sees where the savepoint stands.
        fixed (byte* raw = _raw)
            ConvertPicture(raw, (nuint)(_raw.Length / _height));
        return new NesResumePicture(_rgba.ToArray(), _width, _height);
    }

    internal void Load(NesSavepoint savepoint)
    {
        EnsureUsable();
        if (!savepoint.CoreHash.AsSpan().SequenceEqual(_coreHash))
            throw new InvalidOperationException("The savepoint was created with a different emulator core.");
        // The state carries the recording's battery RAM. The player's battery file stays as it is until they save.
        _holdBattery = true;
        // Let VICE autostart, BlastEm reset the CPU, and Flycast initialize before restoring.
        if (!_hasRun && System is GameSystem.C64 or GameSystem.MegaDrive or GameSystem.Dreamcast)
            Step();
        if (savepoint.AmigaSetup is not null && CanChangeDisk)
        {
            // The captured frame ran with this disk in DF0. Its shoulder presses were already replayed.
            InsertAmigaDisk(savepoint.AmigaDiskInDf0);
            _recordedShoulders = savepoint.AmigaShoulders;
        }
        if (savepoint.PrimeInput is { } prime)
            Step(prime);
        fixed (byte* state = savepoint.State)
        {
            if (_core.Unserialize(state, (nuint)savepoint.State.Length) == 0)
                throw new InvalidOperationException($"{System.CoreName()} could not load the savepoint.");
        }
        if (savepoint.FinalInput is { } buttons)
            Step(buttons);
    }

    /// <summary>SHA-1 of the last picture a replay received, in the core's pixel format with tightly packed rows.</summary>
    internal byte[] PictureSha1() => UsesLiveReplayWorker ? _liveReplayWorker!.Run(PictureSha1) : SHA1.HashData(_raw);


    /// <summary>Play on from a savepoint loaded into a session opened with the recording's Amiga setup.</summary>
    internal void ContinueFromSavepoint()
    {
        _replay = false;
        _isolatedDisks = true;
    }

    public void SaveResume()
    {
        if (!SupportsResumeState)
            throw new InvalidOperationException($"{System.CoreName()} does not support persistent save states.");
        if (UsesLiveReplayWorker)
        {
            _liveReplayWorker!.Run(() => { SaveResume(); return true; });
            return;
        }
        EnsureUsable();
        int size = StateSize();
        if (size == 0)
            throw new InvalidOperationException($"{System.CoreName()} did not provide a resume state.");
        if (_rgba.Length == 0)
            throw new InvalidOperationException($"{System.CoreName()} did not provide a picture for the resume state.");

        // Store the snapshot and its picture together in the same atomic write.
        bool c64 = System == GameSystem.C64;
        byte[] bytes = new byte[ResumeHeaderBytes + size + PictureHeaderBytes + _rgba.Length];
        var payload = bytes.AsSpan(ResumeHeaderBytes, size);
        if (c64)
            ReleaseC64Keys();
        fixed (byte* state = payload)
        {
            bool saved = c64 ? _core.SerializeC64(state, (nuint)size) : _core.Serialize(state, (nuint)size) != 0;
            if (!saved)
                throw new InvalidOperationException(c64
                    ? "VICE could not save this state. Wait for the game to finish loading and try again."
                    : $"{System.CoreName()} could not serialize the resume state.");
        }

        (HasVariableResumeSize ? "AN02"u8 : "AN01"u8).CopyTo(bytes);
        if (HasVariableResumeSize)
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(StateHeaderBytes), size);
        _coreHash.CopyTo(bytes.AsSpan(StateCoreHashOffset, SHA256.HashSizeInBytes));
        byte[]? disk = _workingDisk is null ? null : CurrentDisk();
        ReadOnlySpan<byte> battery = disk is null ? SaveRam() : disk;
        SHA256.HashData(battery, bytes.AsSpan(StateBatteryHashOffset, SHA256.HashSizeInBytes));
        SHA256.HashData(payload, bytes.AsSpan(StatePayloadHashOffset, SHA256.HashSizeInBytes));

        var picture = bytes.AsSpan(ResumeHeaderBytes + size);
        BinaryPrimitives.WriteInt32LittleEndian(picture[PictureWidthOffset..], _width);
        BinaryPrimitives.WriteInt32LittleEndian(picture[PictureHeightOffset..], _height);
        _rgba.CopyTo(picture[PictureHeaderBytes..]);
        SHA256.HashData(picture[PictureWidthOffset..], picture[..SHA256.HashSizeInBytes]);
        // Keep replay RAM isolated through a failed Save, including on disposal.
        bool changed = !battery.IsEmpty && !battery.SequenceEqual(_lastDisk ?? _lastBattery);
        _save.Write(bytes, changed ? battery : []);
        if (changed)
        {
            if (disk is null) _lastBattery = battery.ToArray();
            else _lastDisk = disk;
        }
        _holdBattery = false;
    }

    private byte[]? ReadResume(out bool batteryChanged, out NesResumePicture? picture, bool includePicture)
    {
        batteryChanged = false;
        picture = null;
        try
        {
            using var file = File.OpenRead(_save.State);
            int size;
            if (HasVariableResumeSize)
            {
                if (file.Length < ResumeHeaderBytes)
                    return null;
                Span<byte> storedSize = stackalloc byte[sizeof(int)];
                file.Position = StateHeaderBytes;
                file.ReadExactly(storedSize);
                size = BinaryPrimitives.ReadInt32LittleEndian(storedSize);
                file.Position = 0;
            }
            else
                size = StateSize();
            if (size <= 0 || size > StateSizeLimit)
                return null;
            int stateLength = ResumeHeaderBytes + size;
            if (file.Length < stateLength)
                return null;
            var bytes = new byte[stateLength];
            file.ReadExactly(bytes);
            if (!bytes.AsSpan(0, StateSignatureBytes).SequenceEqual(HasVariableResumeSize ? "AN02"u8 : "AN01"u8) ||
                !bytes.AsSpan(StateCoreHashOffset, SHA256.HashSizeInBytes).SequenceEqual(_coreHash) ||
                !bytes.AsSpan(StatePayloadHashOffset, SHA256.HashSizeInBytes).SequenceEqual(SHA256.HashData(bytes.AsSpan(ResumeHeaderBytes))))
                return null;

            // While a savepoint session holds its battery RAM back, the file on disk still decides.
            ReadOnlySpan<byte> battery = _workingDisk is not null ? CurrentDisk() : _holdBattery ? _lastBattery.AsSpan() : SaveRam();
            batteryChanged = !bytes.AsSpan(StateBatteryHashOffset, SHA256.HashSizeInBytes).SequenceEqual(SHA256.HashData(battery));
            if (batteryChanged)
                return null;
            if (includePicture)
                picture = ReadPicture(file);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (EndOfStreamException) { return null; }
    }

    private int ResumeHeaderBytes => HasVariableResumeSize ? StateHeaderBytes + sizeof(int) : StateHeaderBytes;

    private byte[] CurrentDisk() => WritableDisk.Read(_workingDisk!) ??
        throw new IOException($"The {System.Label()} working disk is missing.");

    private void FlushDisk()
    {
        if (_workingDisk is null || !_hasRun || _replay || _isolatedDisks)
            return;
        foreach (var disk in _extraDisks)
            disk.Flush();
        byte[] bytes = CurrentDisk();
        if (!bytes.AsSpan().SequenceEqual(_lastDisk))
        {
            _save.Recover();
            AtomicFile.Write(_save.Battery, bytes);
            _lastDisk = bytes;
        }
    }

    private static NesResumePicture? ReadPicture(FileStream file)
    {
        long length = file.Length - file.Position;
        if (length < PictureHeaderBytes || length > PictureHeaderBytes + MaxFrameDimension * MaxFrameDimension * 4)
            return null;

        var bytes = new byte[(int)length];
        if (file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length)
            return null;
        int width = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(PictureWidthOffset));
        int height = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(PictureHeightOffset));
        if (width is < 1 or > MaxFrameDimension || height is < 1 or > MaxFrameDimension ||
            length != PictureHeaderBytes + width * height * 4 ||
            !bytes.AsSpan(0, SHA256.HashSizeInBytes).SequenceEqual(SHA256.HashData(bytes.AsSpan(PictureWidthOffset))))
            return null;
        return new NesResumePicture(bytes.AsMemory(PictureHeaderBytes), width, height);
    }

    private static byte[]? ReadSave(string path, int expectedSize)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length != expectedSize)
                throw new InvalidDataException($"Unexpected save size for {Path.GetFileName(path)}.");
            var bytes = new byte[expectedSize];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1)
                throw new InvalidDataException($"{Path.GetFileName(path)} changed while it was being read.");
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private int StateSize(bool savepoint = false)
    {
        if (!SupportsResumeState && !savepoint)
            return 0;
        nuint size = _core.SerializeSize();
        return size <= (nuint)StateSizeLimit ? (int)size : 0;
    }

    private int StateSizeLimit => System switch
    {
        GameSystem.N64 => MaxN64StateBytes,
        GameSystem.Dreamcast => MaxDreamcastStateBytes,
        _ => MaxSaveBytes,
    };

    private Span<byte> SaveRam()
    {
        nuint bytes = _core.MemorySize(0); // RETRO_MEMORY_SAVE_RAM
        if (bytes > MaxSaveBytes)
            throw new InvalidDataException($"{System.CoreName()} supplied an unsupported battery RAM size.");
        void* data = _core.MemoryData(0);
        return data is not null ? new Span<byte>(data, (int)bytes) : Span<byte>.Empty;
    }

    private void FlushBattery()
    {
        if (_holdBattery || _workingDisk is not null)
            return;
        var ram = SaveRam();
        if (!ram.IsEmpty && !ram.SequenceEqual(_lastBattery))
        {
            _save.Recover();
            AtomicFile.Write(_save.Battery, ram);
            _lastBattery = ram.ToArray();
        }
    }

    internal bool SetTiming(Libretro.AvInfo av)
    {
        if (!double.IsFinite(av.Fps) || !double.IsFinite(av.SampleRate) || av.Fps <= 0 || av.SampleRate <= 0)
            return false;
        FramesPerSecond = av.Fps;
        SampleRate = av.SampleRate;
        SetAspect(av.Geometry.Aspect);
        return true;
    }

    internal void SetAspect(float aspect) => AspectRatio = float.IsFinite(aspect) && aspect > 0 ? aspect : 0;

    internal short Input(uint port, uint id) => (short)(((ushort)(port == 0 ? _player1 : _player2) >> (int)id) & 1);

    internal short AnalogInput(uint port, uint index, uint id) =>
        (port == 0 ? _player1Axes : _player2Axes).Read(index, id);

    internal void ReceiveVideo(void* data, uint width, uint height, nuint pitch)
    {
        if (data is null) return; // Duplicate the previous frame.
        int bytesPerPixel = PixelFormat == 1 ? 4 : 2;
        if (width is 0 or > MaxFrameDimension || height is 0 or > MaxFrameDimension ||
            pitch < (nuint)width * (nuint)bytesPerPixel || pitch > 64 * 1024)
        {
            _badFrame = true;
            return;
        }

        _width = (int)width;
        _height = (int)height;
        if (_replay)
        {
            int rowBytes = _width * bytesPerPixel;
            if (_raw.Length != rowBytes * _height)
                _raw = new byte[rowBytes * _height];
            for (int y = 0; y < _height; y++)
                new ReadOnlySpan<byte>((byte*)data + y * (int)pitch, rowBytes).CopyTo(_raw.AsSpan(y * rowBytes));
            return;
        }

        ConvertPicture((byte*)data, pitch);
    }

    private void ConvertPicture(byte* data, nuint pitch)
    {
        int length = _width * _height * 4;
        if (_rgba.Length != length)
            _rgba = new byte[length];

        for (int y = 0; y < _height; y++)
        {
            var row = data + y * (int)pitch;
            var pixels = _rgba.AsSpan(y * _width * 4, _width * 4);
            for (int x = 0; x < _width; x++, pixels = pixels[4..])
            {
                if (PixelFormat == 1)
                {
                    uint pixel = Unsafe.ReadUnaligned<uint>(row + x * 4);
                    pixels[0] = (byte)(pixel >> 16);
                    pixels[1] = (byte)(pixel >> 8);
                    pixels[2] = (byte)pixel;
                }
                else
                {
                    int pixel = Unsafe.ReadUnaligned<ushort>(row + x * 2);
                    pixels[0] = Expand5((pixel >> (PixelFormat == 2 ? 11 : 10)) & 31);
                    int green = (pixel >> 5) & (PixelFormat == 2 ? 63 : 31);
                    pixels[1] = PixelFormat == 2 ? (byte)((green << 2) | (green >> 4)) : Expand5(green);
                    pixels[2] = Expand5(pixel & 31);
                }
                pixels[3] = 255;
            }
        }
    }

    private static byte Expand5(int color) => (byte)((color << 3) | (color >> 2));

    internal nuint ReceiveAudio(short* data, nuint frames)
    {
        if (frames == 0 || _replay) return frames;
        if (data is null || frames > (nuint)((_pcm.Length - _samples) / 2))
        {
            _badFrame = true;
            return 0;
        }

        int samples = (int)frames * 2;
        new ReadOnlySpan<short>(data, samples).CopyTo(_pcm.AsSpan(_samples));
        _samples += samples;
        return frames;
    }

    private void EnsureUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _thread)
            throw new InvalidOperationException("Use the game session on the thread that started it.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (UsesLiveReplayWorker)
        {
            _liveReplayWorker!.Close(Dispose);
            return;
        }
        EnsureUsable();
        try { FlushBattery(); }
        finally
        {
            _disposed = true;
            bool keepScratch = _workingDisk is not null;
            try
            {
                _core.Dispose();
                FlushDisk();
                keepScratch = false;
            }
            finally { _onClosed(this, keepScratch); }
        }
    }
}
