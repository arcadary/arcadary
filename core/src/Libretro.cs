using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Arcadary.Core;

/// <summary>A core startup failure with a message safe to log.</summary>
public class EmulatorLoadException : IOException
{
    internal EmulatorLoadException(string message, Exception? inner = null) : base(message, inner) { }

    internal static EmulatorLoadException For(GameSystem system, string message, Exception? inner = null) =>
        system == GameSystem.Nes ? new MesenLoadException(message, inner) : new EmulatorLoadException(message, inner);
}

public sealed class MesenLoadException : EmulatorLoadException
{
    internal MesenLoadException(string message, Exception? inner = null) : base(message, inner) { }
}

// The callback order follows the libretro lifecycle.
internal sealed unsafe class Libretro : IDisposable
{
    // Common prefix of libretro's basic and extended disk control interfaces.
    [StructLayout(LayoutKind.Sequential)]
    private struct DiskControls
    {
        public delegate* unmanaged[Cdecl]<byte, byte> Eject;
        public delegate* unmanaged[Cdecl]<byte> Ejected;
        public delegate* unmanaged[Cdecl]<uint> Index;
        public delegate* unmanaged[Cdecl]<uint, byte> Select;
        public delegate* unmanaged[Cdecl]<uint> Count;
    }

    private DiskControls _disks;
    private LibretroGraphics? _graphics;

    private bool Insert(uint index) =>
        _disks.Eject(1) != 0 && _disks.Select(index) != 0 && _disks.Eject(0) != 0 &&
        _disks.Ejected() == 0 && _disks.Index() == index;

    internal void ChangeDisk(int number)
    {
        uint previous = _disks.Index();
        if (!Insert((uint)(number - 1)))
        {
            if (!Insert(previous))
                throw new IOException("Unable to restore the previous disk. Restart the game.");
            throw new IOException("Unable to change the disk in DF0.");
        }
    }

    internal string Name { get; }
    private const uint RetroDeviceNone = 0;
    private const uint DualShockDevice = (1 << 8) | 5;
    private readonly nint _library;
    internal readonly delegate* unmanaged[Cdecl]<void> Run, Reset;
    private readonly delegate* unmanaged[Cdecl]<void> _unloadGame, _deinit;
    internal readonly delegate* unmanaged[Cdecl]<nuint> SerializeSize;
    internal readonly delegate* unmanaged[Cdecl]<void*, nuint, byte> Serialize, Unserialize;
    private readonly delegate* unmanaged[Cdecl]<nuint> _n64CheckpointSize;
    private readonly delegate* unmanaged[Cdecl]<void*, nuint, byte> _runWithN64Checkpoint, _restoreN64Checkpoint;
    internal readonly delegate* unmanaged[Cdecl]<uint, void*> MemoryData;
    internal readonly delegate* unmanaged[Cdecl]<uint, nuint> MemorySize;
    private readonly NesSession _session;
    internal string Version { get; } = string.Empty;
    private readonly bool _disableExpansion;
    private static Libretro? s_active;
    private bool _initialized, _loaded;
    private nint _gamePath, _savePath, _systemPath;
    private nint _renderer, _n64SignalProcessor, _n64StickDeadzone, _n64StickSensitivity, _n64RenderThreads, _ps1MemoryCard, _ps1SecondCard;
    private nint _flycastVmus, _flycastThreadedRendering;
    private nint _gameBoyModel, _mesenNoSpriteLimit, _snesEntropy;
    private readonly Dictionary<string, nint> _mameOptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, nint> _amigaOptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, nint> _viceOptions = new(StringComparer.Ordinal);
    private delegate* unmanaged[Cdecl]<byte, uint, uint, ushort, void> _keyboard;
    private bool _savingC64;
    private bool _optionsChanged;
    private GCHandle _gameData;
    private string? _cartridgeDirectory;
    private uint? _zapperDevice;
    private (uint Port, uint Device)? _expansionDisconnect;

    // Angrylion seeds its dither noise per render thread and uses one thread per processor by default, so the
    // picture depends on the device. Published recordings were made with 24 threads: every replay needs the same.
    private const string N64RecordingRenderThreads = "24";

    internal Libretro(NesSession session, string path, string gamePath, byte[]? image, string saveDirectory,
        string cartridgeCache, IReadOnlyDictionary<string, string>? inputOverrides, C64LaunchSettings c64Settings,
        AmigaDisk.LaunchProfile? amigaProfile)
    {
        _session = session;
        _disableExpansion = inputOverrides?.GetValueOrDefault("expansion_port") == "none";
        GameSystem system = session.System;
        string coreName = system.CoreName();
        if (Interlocked.CompareExchange(ref s_active, this, null) is not null)
            throw new InvalidOperationException("Close the existing game session first.");

        try
        {
            _library = NativeLibrary.Load(path);
            Run = (delegate* unmanaged[Cdecl]<void>)Export("retro_run");
            Reset = (delegate* unmanaged[Cdecl]<void>)Export("retro_reset");
            _unloadGame = (delegate* unmanaged[Cdecl]<void>)Export("retro_unload_game");
            _deinit = (delegate* unmanaged[Cdecl]<void>)Export("retro_deinit");
            SerializeSize = (delegate* unmanaged[Cdecl]<nuint>)Export("retro_serialize_size");
            Serialize = (delegate* unmanaged[Cdecl]<void*, nuint, byte>)Export("retro_serialize");
            Unserialize = (delegate* unmanaged[Cdecl]<void*, nuint, byte>)Export("retro_unserialize");
            if (system == GameSystem.N64 &&
                NativeLibrary.TryGetExport(_library, "retro_arcadary_checkpoint_size", out nint checkpointSize) &&
                NativeLibrary.TryGetExport(_library, "retro_arcadary_run_with_checkpoint", out nint runWithCheckpoint) &&
                NativeLibrary.TryGetExport(_library, "retro_arcadary_restore_checkpoint", out nint restoreCheckpoint))
            {
                _n64CheckpointSize = (delegate* unmanaged[Cdecl]<nuint>)checkpointSize;
                _runWithN64Checkpoint = (delegate* unmanaged[Cdecl]<void*, nuint, byte>)runWithCheckpoint;
                _restoreN64Checkpoint = (delegate* unmanaged[Cdecl]<void*, nuint, byte>)restoreCheckpoint;
            }
            MemoryData = (delegate* unmanaged[Cdecl]<uint, void*>)Export("retro_get_memory_data");
            MemorySize = (delegate* unmanaged[Cdecl]<uint, nuint>)Export("retro_get_memory_size");

            if (((delegate* unmanaged[Cdecl]<uint>)Export("retro_api_version"))() != 1)
                throw EmulatorLoadException.For(system, $"{coreName} must use libretro API version 1.");
            SystemInfo info = default;
            ((delegate* unmanaged[Cdecl]<SystemInfo*, void>)Export("retro_get_system_info"))(&info);
            string libraryName = system == GameSystem.Atari2600 ? "tia" : coreName;
            Name = Marshal.PtrToStringUTF8(info.Name) ?? string.Empty;
            if (Name != libraryName)
                throw EmulatorLoadException.For(system, $"Expected the {coreName} libretro core.");
            Version = Marshal.PtrToStringUTF8(info.Version) ?? string.Empty;
            if (system == GameSystem.Arcade && (info.NeedFullPath == 0 || info.BlockExtract == 0))
                throw EmulatorLoadException.For(system, "This MAME core does not accept intact ZIP files by path.");

            string mediaPath = system == GameSystem.Arcade ? gamePath : GameSystems.WithoutArchiveExtension(gamePath);
            bool tape = system == GameSystem.C64 && Path.GetExtension(mediaPath) == ".tap";
            if (info.NeedFullPath != 0 && (mediaPath != gamePath || tape))
            {
                LibraryPath.RejectLink(Path.GetDirectoryName(cartridgeCache)!);
                LibraryPath.RejectLink(cartridgeCache);
                string directory = Path.Combine(cartridgeCache, Guid.NewGuid().ToString("N"));
                if (OperatingSystem.IsWindows())
                    Directory.CreateDirectory(directory);
                else
                    Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                _cartridgeDirectory = directory;
                mediaPath = Path.Combine(directory, Path.GetFileName(mediaPath));
                File.WriteAllBytes(mediaPath, image!);
            }
            _gamePath = Marshal.StringToCoTaskMemUTF8(mediaPath);
            _savePath = Marshal.StringToCoTaskMemUTF8(saveDirectory);
            if (system is GameSystem.Atari7800 or GameSystem.N64 or GameSystem.PlayStation or GameSystem.Amiga or GameSystem.Dreamcast)
            {
                string systemDirectory = Directory.CreateDirectory(Path.Combine(saveDirectory, "system")).FullName;
                _systemPath = Marshal.StringToCoTaskMemUTF8(systemDirectory);
            }
            if (system == GameSystem.Arcade)
            {
                _mameOptions.Add("mame_rotation_mode", Marshal.StringToCoTaskMemUTF8("internal"));
                _mameOptions.Add("mame_media_type", Marshal.StringToCoTaskMemUTF8("rom"));
                _mameOptions.Add("mame_joystick_deadzone", Marshal.StringToCoTaskMemUTF8("0.15"));
                _mameOptions.Add("mame_joystick_saturation", Marshal.StringToCoTaskMemUTF8("0.85"));
                _mameOptions.Add("mame_joystick_threshold", Marshal.StringToCoTaskMemUTF8("0.3"));
            }
            if (system == GameSystem.Nes && inputOverrides?.GetValueOrDefault("remove_sprite_limit") == "enabled")
                _mesenNoSpriteLimit = Marshal.StringToCoTaskMemUTF8("enabled");
            if (system == GameSystem.N64)
            {
                _renderer = Marshal.StringToCoTaskMemUTF8("angrylion");
                _n64SignalProcessor = Marshal.StringToCoTaskMemUTF8("cxd4");
                // Keep the recorded settings for the lifetime of the core, including live takeover.
                if (session.IsN64RecordingReplay)
                {
                    _n64StickDeadzone = Marshal.StringToCoTaskMemUTF8("15");
                    _n64RenderThreads = Marshal.StringToCoTaskMemUTF8(N64RecordingRenderThreads);
                }
                // Mupen leaves the stick multiplier at zero if the frontend omits this option.
                _n64StickSensitivity = Marshal.StringToCoTaskMemUTF8("100");
            }
            if (system == GameSystem.Dreamcast)
            {
                _flycastVmus = Marshal.StringToCoTaskMemUTF8("All VMUs");
                _flycastThreadedRendering = Marshal.StringToCoTaskMemUTF8("disabled");
            }
            if (system == GameSystem.PlayStation)
            {
                _renderer = Marshal.StringToCoTaskMemUTF8("Software");
                _ps1MemoryCard = Marshal.StringToCoTaskMemUTF8("Libretro");
                _ps1SecondCard = Marshal.StringToCoTaskMemUTF8("None");
            }
            // bsnes randomizes memory at power-on by default; recordings and savepoints need the same start every time.
            if (system == GameSystem.Snes)
                _snesEntropy = Marshal.StringToCoTaskMemUTF8("None");
            if (system is GameSystem.GameBoy or GameSystem.GameBoyColor)
                _gameBoyModel = Marshal.StringToCoTaskMemUTF8(system.Label());
            if (system == GameSystem.C64)
                foreach (var (key, value) in c64Settings.CoreOptions(Path.GetExtension(mediaPath), session.IsC64Replay))
                    _viceOptions.Add(key, Marshal.StringToCoTaskMemUTF8(value));
            if (amigaProfile is not null)
                foreach (var (key, value) in AmigaDisk.CoreOptions(amigaProfile, session.AmigaDriveCount))
                    _amigaOptions.Add(key, Marshal.StringToCoTaskMemUTF8(value));
            ((delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<uint, void*, byte>, void>)Export("retro_set_environment"))(&Environment);
            ((delegate* unmanaged[Cdecl]<void>)Export("retro_init"))();
            _initialized = true;

            // Mesen initializes the state used by these callbacks in retro_init.
            ((delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<void*, uint, uint, nuint, void>, void>)Export("retro_set_video_refresh"))(&Video);
            ((delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<short, short, void>, void>)Export("retro_set_audio_sample"))(&AudioSample);
            ((delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<short*, nuint, nuint>, void>)Export("retro_set_audio_sample_batch"))(&AudioBatch);
            ((delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<void>, void>)Export("retro_set_input_poll"))(&InputPoll);
            ((delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<uint, uint, uint, uint, short>, void>)Export("retro_set_input_state"))(&InputState);

            var game = new GameInfo { Path = _gamePath };
            if (info.NeedFullPath == 0)
            {
                if (image is null)
                    throw EmulatorLoadException.For(system, $"{coreName} must load this disc from its path.");
                // The core may retain the buffer until it unloads the cartridge.
                _gameData = GCHandle.Alloc(image, GCHandleType.Pinned);
                game.Data = (void*)_gameData.AddrOfPinnedObject();
                game.Size = (nuint)image.Length;
            }
            if (((delegate* unmanaged[Cdecl]<GameInfo*, byte>)Export("retro_load_game"))(&game) == 0)
                throw EmulatorLoadException.For(system, $"{coreName} could not load this {system.Label()} game.");
            _loaded = true;
            if (system == GameSystem.Dreamcast)
            {
                if (_graphics is null)
                    throw new EmulatorLoadException("Flycast needs a supported OpenGL context.");
                _graphics.Reset();
            }
            if (session.AmigaDiskCount > 1 &&
                (_disks.Eject == null || _disks.Ejected == null || _disks.Index == null ||
                 _disks.Select == null || _disks.Count == null || _disks.Count() != session.AmigaDiskCount ||
                 _disks.Index() != 0 || _disks.Ejected() != 0))
                throw new EmulatorLoadException("PUAE could not mount the complete Amiga disk set.");
            if (session.IsC64Replay)
                PinViceRandomness();

            AvInfo av = default;
            ((delegate* unmanaged[Cdecl]<AvInfo*, void>)Export("retro_get_system_av_info"))(&av);
            session.SetTiming(av);
            var device = (delegate* unmanaged[Cdecl]<uint, uint, void>)Export("retro_set_controller_port_device");
            uint playerDevice = system == GameSystem.PlayStation ? DualShockDevice : 1;
            device(0, playerDevice);
            device(1, session.UsesZapper
                ? _zapperDevice ?? throw EmulatorLoadException.For(system, "This core does not offer a Zapper on controller port 2.")
                : playerDevice);
            if (_expansionDisconnect is { } expansion)
                device(expansion.Port, expansion.Device);
            if (system is GameSystem.N64 or GameSystem.Dreamcast)
            {
                device(2, RetroDeviceNone);
                device(3, RetroDeviceNone);
            }
        }
        catch (Exception error)
        {
            Dispose();
            // Native loader messages may include file paths.
            var message = error switch
            {
                DllNotFoundException => $"The native loader could not load {coreName} or one of its dependencies.",
                BadImageFormatException => $"The {coreName} core has an unsupported binary format or architecture.",
                EntryPointNotFoundException => $"The {coreName} core is missing a required libretro entry point.",
                _ => null,
            };
            if (message is not null)
                throw EmulatorLoadException.For(system, message, error);
            throw;
        }
    }

    private nint Export(string name) => NativeLibrary.GetExport(_library, name);

    internal bool HasN64ReplayCheckpoints => _n64CheckpointSize != null;
    internal nuint N64CheckpointSize() => _n64CheckpointSize == null ? 0 : _n64CheckpointSize();

    internal bool RunWithN64Checkpoint(Span<byte> state)
    {
        fixed (byte* bytes = state)
            return _runWithN64Checkpoint(bytes, (nuint)state.Length) != 0;
    }

    internal bool RestoreN64Checkpoint(ReadOnlySpan<byte> state)
    {
        fixed (byte* bytes = state)
            return _restoreN64Checkpoint(bytes, (nuint)state.Length) != 0;
    }

    // VICE fills RAM and delays autostart at random on every power-on, so the same inputs would play
    // differently each time. Its tape and drive wobble use floating point that rounds differently in
    // each platform's build, which changes loading times. The playthrough tools must pin the same
    // resources and seed (systems.py "c64").
    private static readonly string[] ViceRandomResources =
        ["RAMInitRandomChance", "RAMInitRepeatRandom", "RAMInitStartRandom", "AutostartDelayRandom",
         "DatasetteTapeWobbleAmplitude", "Drive8WobbleAmplitude", "Drive9WobbleAmplitude",
         "Drive10WobbleAmplitude", "Drive11WobbleAmplitude"];

    private void PinViceRandomness()
    {
        if (!NativeLibrary.TryGetExport(_library, "resources_set_int", out nint set) ||
            !NativeLibrary.TryGetExport(_library, "lib_rand_seed", out nint seed))
            throw EmulatorLoadException.For(GameSystem.C64, "This VICE build does not expose its settings for repeatable play.");
        var setInt = (delegate* unmanaged[Cdecl]<byte*, int, int>)set;
        foreach (string resource in ViceRandomResources)
        {
            byte[] name = System.Text.Encoding.ASCII.GetBytes(resource + "\0");
            fixed (byte* text = name)
                if (setInt(text, 0) != 0)
                    throw EmulatorLoadException.For(GameSystem.C64, $"This VICE build has no {resource} setting.");
        }
        ((delegate* unmanaged[Cdecl]<ulong, void>)seed)(0);
    }

    internal void Key(uint key, bool pressed)
    {
        if (_keyboard != null)
            _keyboard(pressed ? (byte)1 : (byte)0, key, key is >= 32 and <= 126 ? key : 0, 0);
    }

    /// <summary>PUAE captures an exact savestate on frames run with puae_savestate_capture on. It reads the option at its next frame.</summary>
    internal void SetExactStateCapture(bool enabled)
    {
        const string key = "puae_savestate_capture";
        if (!_amigaOptions.TryGetValue(key, out nint old))
            throw new InvalidOperationException("The Amiga launch options lack the savestate capture option.");
        _amigaOptions[key] = Marshal.StringToCoTaskMemUTF8(enabled ? "enabled" : "disabled");
        Marshal.FreeCoTaskMem(old);
        _optionsChanged = true;
    }

    internal bool SerializeC64(void* state, nuint size)
    {
        _savingC64 = true;
        try { return Serialize(state, size) != 0; }
        finally { _savingC64 = false; }
    }

    private const uint ExperimentalEnvironmentCommand = 0x10000;

    private enum EnvironmentCommand : uint
    {
        GetCanDupe = 3,
        Shutdown = 7,
        GetSystemDirectory = 9,
        SetPixelFormat = 10,
        SetKeyboardCallback = 12,
        SetDiskControlInterface = 13,
        SetHwRender = 14,
        GetVariable = 15,
        SetVariables = 16,
        GetVariableUpdate = 17,
        GetLogInterface = 27,
        GetSaveDirectory = 31,
        SetSystemAvInfo = 32,
        SetControllerInfo = 35,
        SetGeometry = 37,
        GetLedInterface = 46 | ExperimentalEnvironmentCommand,
        GetCoreOptionsVersion = 52,
        GetPreferredHwRender = 56,
        GetDiskControlInterfaceVersion = 57,
        SetDiskControlExtInterface = 58,
        GetSavestateContext = 72 | ExperimentalEnvironmentCommand,
        GetTargetSampleRate = 81 | ExperimentalEnvironmentCommand,
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte Environment(uint rawCommand, void* data)
    {
        var core = s_active!;
        var command = (EnvironmentCommand)rawCommand;
        if (command == EnvironmentCommand.Shutdown)
        {
            core._session.ShutdownRequested = true;
            return 1;
        }
        if (data is null)
            return 0;

        switch (command)
        {
            case EnvironmentCommand.GetDiskControlInterfaceVersion when core._session.AmigaDiskCount > 1:
                *(uint*)data = 1;
                return 1;
            case EnvironmentCommand.SetDiskControlInterface or EnvironmentCommand.SetDiskControlExtInterface when core._session.AmigaDiskCount > 1:
                core._disks = *(DiskControls*)data;
                return 1;
            case EnvironmentCommand.GetCanDupe: *(byte*)data = 1; return 1;
            case EnvironmentCommand.GetSystemDirectory: *(nint*)data = core._systemPath != 0 ? core._systemPath : core._savePath; return 1;
            case EnvironmentCommand.GetSaveDirectory: *(nint*)data = core._savePath; return 1;
            case EnvironmentCommand.SetPixelFormat:
                int format = *(int*)data;
                if ((uint)format > 2) return 0;
                core._session.PixelFormat = format;
                return 1;
            case EnvironmentCommand.GetPreferredHwRender when core._session.System == GameSystem.Dreamcast: // Preferred hardware renderer
                *(uint*)data = 3; // OpenGL core profile
                return 1;
            case EnvironmentCommand.SetHwRender when core._session.System == GameSystem.Dreamcast: // Hardware renderer
                if (core._graphics is not null)
                    return 0;
                core._graphics = LibretroGraphics.Create(data);
                return core._graphics is not null ? (byte)1 : (byte)0;
            case EnvironmentCommand.SetKeyboardCallback when core._session.System == GameSystem.C64:
                core._keyboard = *(delegate* unmanaged[Cdecl]<byte, uint, uint, ushort, void>*)data;
                return 1;
            case EnvironmentCommand.SetVariables when core._session.System == GameSystem.C64:
                ReadOptionDefaults((Variable*)data, core._viceOptions);
                return 1;
            case EnvironmentCommand.SetVariables when core._session.IsAmigaRecordingReplay:
                // The recording frontend answers PUAE's unpinned options with their declared defaults.
                ReadOptionDefaults((Variable*)data, core._amigaOptions);
                return 1;
            case EnvironmentCommand.GetVariable when core._session.System is GameSystem.C64 or GameSystem.Amiga or GameSystem.Arcade:
                var options = core._session.System switch
                {
                    GameSystem.Amiga => core._amigaOptions,
                    GameSystem.Arcade => core._mameOptions,
                    _ => core._viceOptions,
                };
                var configured = (Variable*)data;
                configured->Value = Marshal.PtrToStringUTF8(configured->Key) is { } key
                    ? options.GetValueOrDefault(key) : 0;
                return configured->Value != 0 ? (byte)1 : (byte)0;
            case EnvironmentCommand.GetVariable when core._flycastVmus != 0 || core._mesenNoSpriteLimit != 0 || core._gameBoyModel != 0 || core._snesEntropy != 0 ||
                core._session.System is GameSystem.N64 or GameSystem.PlayStation:
                var variable = (Variable*)data;
                variable->Value = Marshal.PtrToStringUTF8(variable->Key) switch
                {
                    "reicast_per_content_vmus" => core._flycastVmus,
                    "reicast_threaded_rendering" => core._flycastThreadedRendering,
                    "mesen_nospritelimit" => core._mesenNoSpriteLimit,
                    "mupen64plus-rdp-plugin" or "swanstation_GPU_Renderer" => core._renderer,
                    "mupen64plus-rsp-plugin" => core._n64SignalProcessor,
                    "mupen64plus-astick-deadzone" => core._n64StickDeadzone,
                    "mupen64plus-astick-sensitivity" => core._n64StickSensitivity,
                    "mupen64plus-angrylion-multithread" => core._n64RenderThreads,
                    "swanstation_MemoryCards_Card1Type" => core._ps1MemoryCard,
                    "swanstation_MemoryCards_Card2Type" => core._ps1SecondCard,
                    "sameboy_model" => core._gameBoyModel,
                    "bsnes_entropy" => core._snesEntropy,
                    _ => 0,
                };
                return variable->Value != 0 ? (byte)1 : (byte)0;
            case EnvironmentCommand.GetVariableUpdate:
                *(byte*)data = core._optionsChanged ? (byte)1 : (byte)0;
                core._optionsChanged = false;
                return 1;
            case EnvironmentCommand.GetLogInterface when core._gameBoyModel != 0 || core._session.System is GameSystem.N64 or GameSystem.PlayStation or GameSystem.C64 or GameSystem.Amiga or GameSystem.Arcade or GameSystem.Dreamcast:
                // The core may call its printf-style logger without checking for null.
                *(delegate* unmanaged[Cdecl]<int, nint, void>*)data = &DiscardLog;
                return 1;
            case EnvironmentCommand.SetSystemAvInfo: return core._session.SetTiming(*(AvInfo*)data) ? (byte)1 : (byte)0;
            case EnvironmentCommand.SetControllerInfo:
                if (core._session.UsesZapper)
                {
                    var ports = (ControllerInfo*)data;
                    core._zapperDevice = ports[0].Types is null ? null : FindDevice(ports[1], "Zapper");
                }
                if (core._disableExpansion)
                    core._expansionDisconnect = FindExpansionDisconnect((ControllerInfo*)data);
                return 1;
            case EnvironmentCommand.SetGeometry: core._session.SetAspect(((Geometry*)data)->Aspect); return 1;
            case EnvironmentCommand.GetCoreOptionsVersion: *(uint*)data = 0; return 1; // Legacy options
            case EnvironmentCommand.GetLedInterface when core._session.System is GameSystem.C64 or GameSystem.Amiga:
                *(delegate* unmanaged[Cdecl]<int, int, void>*)data = &SetLed;
                return 1;
            case EnvironmentCommand.GetSavestateContext when core._session.System == GameSystem.C64:
                // VICE refuses a runahead snapshot while autostart is still running.
                *(int*)data = core._savingC64 ? 2 : 0;
                return 1;
            case EnvironmentCommand.GetTargetSampleRate when core._gameBoyModel != 0:
                // SameBoy otherwise emits audio at half the Game Boy's CPU clock rate.
                *(uint*)data = 48000;
                return 1;
            default: return 0;
        }
    }

    private static void ReadOptionDefaults(Variable* variables, Dictionary<string, nint> options)
    {
        for (int i = 0; i < 4096 && variables[i].Key != 0; i++)
        {
            if (Marshal.PtrToStringUTF8(variables[i].Key) is not { } key || options.ContainsKey(key) ||
                Marshal.PtrToStringUTF8(variables[i].Value) is not { } description)
                continue;
            int start = description.IndexOf("; ", StringComparison.Ordinal);
            if (start < 0)
                continue;
            int end = description.IndexOf('|', start + 2);
            string value = end < 0 ? description[(start + 2)..] : description[(start + 2)..end];
            options.Add(key, Marshal.StringToCoTaskMemUTF8(value));
        }
    }

    private static uint? FindDevice(ControllerInfo info, string name)
    {
        if (info.Types is null)
            return null;
        for (uint i = 0; i < info.Count; i++)
            if (Marshal.PtrToStringUTF8(info.Types[i].Description) == name)
                return info.Types[i].Id;
        return null;
    }

    private static (uint Port, uint Device)? FindExpansionDisconnect(ControllerInfo* ports)
    {
        (uint Port, uint Device)? fallback = null;
        // libretro reports ports in index order and ends the array with a null types pointer.
        for (uint port = 0; ports[port].Types is not null; port++)
        {
            bool expansion = false;
            bool turboFile = false;
            uint? none = null;
            var info = ports[port];
            for (uint i = 0; i < info.Count; i++)
            {
                var type = info.Types[i];
                switch (Marshal.PtrToStringUTF8(type.Description))
                {
                    case "Expansion Port": expansion = true; break;
                    case "Ascii Turbo File": turboFile = true; break;
                    case "None": none = type.Id; break;
                }
            }
            if (expansion && none is { } device)
                return (port, device);

            // Pinned Mesen 0.9.9 lists the Famicom Turbo File only on the expansion port.
            // It omits "None" from the list but honors libretro's RETRO_DEVICE_NONE there.
            if (turboFile)
                fallback = (port, none ?? RetroDeviceNone);
        }
        return fallback;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Video(void* data, uint width, uint height, nuint pitch)
    {
        var core = s_active!;
        if (data == (void*)-1)
            core._graphics?.ReadFrame(core._session, width, height);
        else
            core._session.ReceiveVideo(data, width, height, pitch);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void AudioSample(short left, short right)
    {
        short* sample = stackalloc short[2] { left, right };
        s_active!._session.ReceiveAudio(sample, 1);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nuint AudioBatch(short* data, nuint frames) => s_active!._session.ReceiveAudio(data, frames);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void InputPoll() { }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void DiscardLog(int level, nint format) { }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SetLed(int led, int state)
    {
        // PUAE and VICE both use light 1 for any floppy drive.
        if (led == 1)
            s_active!._session.DiskActive = state != 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static short InputState(uint port, uint device, uint index, uint id)
    {
        var session = s_active!._session;
        if (device == 1 && index == 0 && id < 16 && port < 2)
            return session.Input(port, id);
        if (device == 5 && port < 2 && (session.Gamepad.ArcadeDriving ||
            session.System == GameSystem.Dreamcast ||
            session.System is GameSystem.N64 or GameSystem.PlayStation && index < 2 && id < 2))
            return session.AnalogInput(port, index, id);
        // Mesen polls the frontend pointer and mouse at index zero even for a port-two Zapper.
        if (!session.UsesZapper || port != 0 || index != 0)
            return 0;
        return (device, id) switch
        {
            (6, 0) => session.Zapper.X,
            (6, 1) => session.Zapper.Y,
            (2, 2) => session.Zapper.Trigger ? (short)1 : (short)0,
            _ => 0,
        };
    }

    public void Dispose()
    {
        if (_loaded) _unloadGame();
        _graphics?.Dispose();
        if (_initialized) _deinit();
        if (_gameData.IsAllocated) _gameData.Free();
        Marshal.FreeCoTaskMem(_gamePath);
        Marshal.FreeCoTaskMem(_savePath);
        Marshal.FreeCoTaskMem(_systemPath);
        Marshal.FreeCoTaskMem(_renderer);
        Marshal.FreeCoTaskMem(_n64SignalProcessor);
        Marshal.FreeCoTaskMem(_n64StickDeadzone);
        Marshal.FreeCoTaskMem(_n64StickSensitivity);
        Marshal.FreeCoTaskMem(_n64RenderThreads);
        Marshal.FreeCoTaskMem(_ps1MemoryCard);
        Marshal.FreeCoTaskMem(_ps1SecondCard);
        Marshal.FreeCoTaskMem(_flycastVmus);
        Marshal.FreeCoTaskMem(_flycastThreadedRendering);
        Marshal.FreeCoTaskMem(_gameBoyModel);
        Marshal.FreeCoTaskMem(_mesenNoSpriteLimit);
        Marshal.FreeCoTaskMem(_snesEntropy);
        foreach (nint value in _mameOptions.Values)
            Marshal.FreeCoTaskMem(value);
        foreach (nint value in _amigaOptions.Values)
            Marshal.FreeCoTaskMem(value);
        foreach (nint value in _viceOptions.Values)
            Marshal.FreeCoTaskMem(value);
        if (_library != 0) NativeLibrary.Free(_library);
        NesCore.DeleteScratch(_cartridgeDirectory);
        Interlocked.CompareExchange(ref s_active, null, this);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemInfo { internal nint Name, Version, Extensions; internal byte NeedFullPath, BlockExtract; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Variable { internal nint Key, Value; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GameInfo { internal nint Path; internal void* Data; internal nuint Size; internal nint Meta; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ControllerDescription { internal nint Description; internal uint Id; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ControllerInfo { internal ControllerDescription* Types; internal uint Count; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Geometry { internal uint Width, Height, MaxWidth, MaxHeight; internal float Aspect; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AvInfo { internal Geometry Geometry; internal double Fps, SampleRate; }
}
