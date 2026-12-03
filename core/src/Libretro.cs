using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Arcadary.Core;

/// <summary>A Mesen startup failure with a message safe to log.</summary>
public sealed class MesenLoadException : IOException
{
    internal MesenLoadException(string message, Exception? inner = null) : base(message, inner) { }
}

// The Mesen callback order follows the libretro lifecycle.
internal sealed unsafe class Libretro : IDisposable
{
    internal const string Name = "Mesen";
    private readonly nint _library;
    internal readonly delegate* unmanaged[Cdecl]<void> Run, Reset;
    private readonly delegate* unmanaged[Cdecl]<void> _unloadGame, _deinit;
    internal readonly delegate* unmanaged[Cdecl]<nuint> SerializeSize;
    internal readonly delegate* unmanaged[Cdecl]<void*, nuint, byte> Serialize, Unserialize;
    internal readonly delegate* unmanaged[Cdecl]<uint, void*> MemoryData;
    internal readonly delegate* unmanaged[Cdecl]<uint, nuint> MemorySize;
    private readonly NesSession _session;
    internal string Version { get; } = string.Empty;
    private static Libretro? s_active;
    private bool _initialized, _loaded;
    private nint _gamePath, _savePath;
    private GCHandle _gameData;

    internal Libretro(NesSession session, string path, string gamePath, byte[] image, string saveDirectory)
    {
        _session = session;
        if (Interlocked.CompareExchange(ref s_active, this, null) is not null)
            throw new InvalidOperationException("Close the existing NES session first.");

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
            MemoryData = (delegate* unmanaged[Cdecl]<uint, void*>)Export("retro_get_memory_data");
            MemorySize = (delegate* unmanaged[Cdecl]<uint, nuint>)Export("retro_get_memory_size");

            if (((delegate* unmanaged[Cdecl]<uint>)Export("retro_api_version"))() != 1)
                throw new MesenLoadException("Mesen must use libretro API version 1.");
            SystemInfo info = default;
            ((delegate* unmanaged[Cdecl]<SystemInfo*, void>)Export("retro_get_system_info"))(&info);
            if (Marshal.PtrToStringUTF8(info.Name) != Name)
                throw new MesenLoadException("Expected the Mesen libretro core.");
            Version = Marshal.PtrToStringUTF8(info.Version) ?? string.Empty;

            _gamePath = Marshal.StringToCoTaskMemUTF8(gamePath);
            _savePath = Marshal.StringToCoTaskMemUTF8(saveDirectory);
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
                // The core may retain the buffer until it unloads the cartridge.
                _gameData = GCHandle.Alloc(image, GCHandleType.Pinned);
                game.Data = (void*)_gameData.AddrOfPinnedObject();
                game.Size = (nuint)image.Length;
            }
            if (((delegate* unmanaged[Cdecl]<GameInfo*, byte>)Export("retro_load_game"))(&game) == 0)
                throw new MesenLoadException("Mesen could not load this NES cartridge.");
            _loaded = true;

            AvInfo av = default;
            ((delegate* unmanaged[Cdecl]<AvInfo*, void>)Export("retro_get_system_av_info"))(&av);
            session.SetTiming(av);
            var device = (delegate* unmanaged[Cdecl]<uint, uint, void>)Export("retro_set_controller_port_device");
            device(0, 1);
            device(1, 1);
        }
        catch (Exception error)
        {
            Dispose();
            // Native loader messages may include file paths.
            var message = error switch
            {
                DllNotFoundException => "The native loader could not load Mesen or one of its dependencies.",
                BadImageFormatException => "The Mesen core has an unsupported binary format or architecture.",
                EntryPointNotFoundException => "The Mesen core is missing a required libretro entry point.",
                _ => null,
            };
            if (message is not null)
                throw new MesenLoadException(message, error);
            throw;
        }
    }

    private nint Export(string name) => NativeLibrary.GetExport(_library, name);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte Environment(uint command, void* data)
    {
        var core = s_active!;
        if (command == 7) // Shutdown
        {
            core._session.ShutdownRequested = true;
            return 1;
        }
        if (data is null)
            return 0;

        switch (command)
        {
            case 3: *(byte*)data = 1; return 1; // Can dupe
            case 9: case 31: *(nint*)data = core._savePath; return 1; // System/save directory
            case 10: // Pixel format
                int format = *(int*)data;
                if ((uint)format > 2) return 0;
                core._session.PixelFormat = format;
                return 1;
            case 17: *(byte*)data = 0; return 1; // Options never changed
            case 32: return core._session.SetTiming(*(AvInfo*)data) ? (byte)1 : (byte)0;
            case 37: core._session.SetAspect(((Geometry*)data)->Aspect); return 1;
            case 52: *(uint*)data = 0; return 1; // Legacy options
            default: return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Video(void* data, uint width, uint height, nuint pitch) => s_active!._session.ReceiveVideo(data, width, height, pitch);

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
    private static short InputState(uint port, uint device, uint index, uint id)
        => device == 1 && index == 0 && id < 16 && port < 2 ? s_active!._session.Input(port, id) : (short)0;

    public void Dispose()
    {
        if (_loaded) _unloadGame();
        if (_initialized) _deinit();
        if (_gameData.IsAllocated) _gameData.Free();
        Marshal.FreeCoTaskMem(_gamePath);
        Marshal.FreeCoTaskMem(_savePath);
        if (_library != 0) NativeLibrary.Free(_library);
        Interlocked.CompareExchange(ref s_active, null, this);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemInfo { internal nint Name, Version, Extensions; internal byte NeedFullPath, BlockExtract; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GameInfo { internal nint Path; internal void* Data; internal nuint Size; internal nint Meta; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Geometry { internal uint Width, Height, MaxWidth, MaxHeight; internal float Aspect; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AvInfo { internal Geometry Geometry; internal double Fps, SampleRate; }
}
