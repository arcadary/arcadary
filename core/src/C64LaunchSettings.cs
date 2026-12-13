namespace Arcadary.Core;

internal readonly record struct C64LaunchSettings(string JoystickPort, string Model, uint StartKey, uint SelectKey, bool? TrueDriveEmulation = null)
{
    internal static C64LaunchSettings From(IReadOnlyDictionary<string, string>? overrides)
    {
        string port = overrides?.GetValueOrDefault("joystick_port") == "port_1" ? "1" : "2";
        string model = overrides?.GetValueOrDefault("video_standard") == "ntsc" ? "C64 NTSC" : "C64 PAL";
        uint key = overrides?.GetValueOrDefault("start_key") switch
        {
            "space" => 32, "return" => 13, "f1" => 282, "f2" => 283, "f3" => 284, "f4" => 285,
            "f5" => 286, "f6" => 287, "f7" => 288, "f8" => 289, _ => 0,
        };
        uint selectKey = overrides?.GetValueOrDefault("select_key") == "space" ? 32u : 0u;
        bool? trueDrive = overrides?.GetValueOrDefault("true_drive_emulation") switch { "enabled" => true, "disabled" => false, _ => null };
        return new(port, model, key, selectKey, trueDrive);
    }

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
            ["vice_mapper_select"] = "---",
            ["vice_mapper_start"] = "---",
            ["vice_mapper_r3"] = "TOGGLE_VKBD",
        };
        if (!replay && extension == ".tap")
        {
            options["vice_autoloadwarp"] = "disabled";
            options["vice_datasette_sound"] = "disabled";
            options["vice_datasette_hotkeys"] = "disabled";
        }
        return options;
    }
}
