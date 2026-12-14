namespace Arcadary.Core;

internal readonly record struct C64LaunchSettings(string JoystickPort, string Model, uint StartKey, uint SelectKey, bool? TrueDriveEmulation,
    C64Bindings Bindings)
{
    internal static C64LaunchSettings From(IReadOnlyDictionary<string, string>? overrides)
    {
        string port = overrides?.GetValueOrDefault("joystick_port") == "port_1" ? "1" : "2";
        string model = overrides?.GetValueOrDefault("video_standard") == "ntsc" ? "C64 NTSC" : "C64 PAL";
        bool? trueDrive = overrides?.GetValueOrDefault("true_drive_emulation") switch { "enabled" => true, "disabled" => false, _ => null };
        return new(port, model, TapKey(overrides?.GetValueOrDefault("start_key")), TapKey(overrides?.GetValueOrDefault("select_key")),
            trueDrive, new C64Bindings(overrides));
    }

    private static uint TapKey(string? name) => name switch
    {
        "space" => 32, "return" => 13, "f1" => 282, "f2" => 283, "f3" => 284, "f4" => 285,
        "f5" => 286, "f6" => 287, "f7" => 288, "f8" => 289, _ => 0,
    };

    internal bool EmulatesDrive(bool replay) => TrueDriveEmulation ?? !replay;

    internal Dictionary<string, string> CoreOptions(string extension, bool replay)
    {
        bool disk = C64Media.IsDisk(extension);
        bool writableDisk = !replay && disk;
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["vice_c64_model"] = Model,
            ["vice_joyport"] = JoystickPort,
            ["vice_sound_sample_rate"] = "48000",
            ["vice_read_vicerc"] = "disabled",
            ["vice_drive_true_emulation"] = disk && EmulatesDrive(replay) ? "enabled" : "disabled",
            ["vice_floppy_write_protection"] = writableDisk ? "disabled" : "enabled",
            ["vice_autostart"] = "enabled",
            ["vice_easyflash_write_protection"] = "enabled",
        };
        foreach (var (key, value) in Bindings.Options)
            options[key] = value;
        if (!replay && extension == ".tap")
        {
            options["vice_autoloadwarp"] = "disabled";
            options["vice_datasette_sound"] = "disabled";
            options["vice_datasette_hotkeys"] = "disabled";
        }
        return options;
    }
}
