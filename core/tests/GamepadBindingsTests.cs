using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class GamepadBindingsTests
{
    public static TheoryData<GameSystem> Consoles =>
        [GameSystem.Nes, GameSystem.Snes, GameSystem.N64, GameSystem.PlayStation, GameSystem.GameBoy, GameSystem.GameBoyColor,
         GameSystem.Atari2600, GameSystem.Atari7800, GameSystem.Arcade, GameSystem.MegaDrive];

    [Theory]
    [MemberData(nameof(Consoles))]
    public void AnyButtonSendsAnyInputOfTheConsole(GameSystem system)
    {
        var inputs = GamepadBindings.Inputs(system);
        Assert.NotEmpty(inputs);
        foreach (var button in Enum.GetValues<PadButton>())
        {
            Assert.False(new GamepadBindings(system).Replaces(button));
            foreach (var (name, input) in inputs)
            {
                var pad = new GamepadBindings(system, new Dictionary<string, string> { [GamepadBindings.Setting(button)] = name });
                Assert.True(pad.Replaces(button));
                Assert.Equal(input, pad.Assigned(button));
                Assert.Equal(input.Label, pad.Label(button));
                Assert.True(input.Buttons != NesButtons.None || input.CStickX != 0 || input.CStickY != 0, name);
            }
        }
    }

    [Fact]
    public void AYButtonWorksOnTheNesAndNoneSwitchesAButtonOff()
    {
        var pad = new GamepadBindings(GameSystem.Nes, new Dictionary<string, string>
        {
            ["y_action"] = "a", ["x_action"] = "none", ["l2_action"] = "start", ["b_action"] = "z",
        });
        Assert.Equal(NesButtons.A, pad.Assigned(PadButton.Y).Buttons);
        Assert.Equal(("a", "", "start"), (pad.Label(PadButton.Y), pad.Label(PadButton.X), pad.Label(PadButton.L2)));
        Assert.True(pad.Replaces(PadButton.X));
        // An input the console does not have leaves the usual layout in place.
        Assert.False(pad.Replaces(PadButton.B));
        Assert.Equal("b", pad.Label(PadButton.B));
    }

    [Fact]
    public void DrivingPreservesGearButtonsAndRespectsTriggerOverrides()
    {
        var pad = new GamepadBindings(GameSystem.Arcade, new Dictionary<string, string> { ["l2_action"] = "x" }, "crzytaxi");
        Assert.True(pad.SeparateDriveAndReverse);
        Assert.Equal(("b", "a", "x", "accelerator"), (pad.Label(PadButton.A), pad.Label(PadButton.B),
            pad.Label(PadButton.L2), pad.Label(PadButton.R2)));
        Assert.Equal(new GamepadAxes(-32767, 0, 0, 0, 0, 32767), pad.DrivingAxes(-1, 1, 1));
        Assert.False(new GamepadBindings(GameSystem.Arcade, mameShortname: "outrun").SeparateDriveAndReverse);
        Assert.False(new GamepadBindings(GameSystem.Arcade, mameShortname: "polepos").ArcadeDriving);
    }

    [Fact]
    public void SelectStartsTwoPlayersOnlyWhereAnArcadeReleaseSaysSo()
    {
        var overrides = new Dictionary<string, string> { ["two_player_start"] = "select_start" };
        Assert.True(new GamepadBindings(GameSystem.Arcade, overrides).SelectStartsTwoPlayers);
        Assert.False(new GamepadBindings(GameSystem.Arcade).SelectStartsTwoPlayers);
        Assert.False(new GamepadBindings(GameSystem.Snes, overrides).SelectStartsTwoPlayers);
    }

    [Fact]
    public void Atari7800LabelsTheYButtonAsReset()
    {
        var pad = new GamepadBindings(GameSystem.Atari7800);
        Assert.Equal(GamepadBindings.Inputs(GameSystem.Atari7800)["reset"].Label, pad.Label(PadButton.Y));
    }

    [Fact]
    public void AnAssignmentTakesPrecedenceOverTheControllerProfile()
    {
        var overrides = new Dictionary<string, string> { ["pad_lt"] = "l", ["pad_south"] = "a", ["a_action"] = "r" };
        var pad = new GamepadBindings(GameSystem.Snes, overrides);
        Assert.Equal(("r", "l", "y"), (pad.Label(PadButton.A), pad.Label(PadButton.L2), pad.Label(PadButton.X)));
        Assert.Equal(NesButtons.R, pad.Assigned(PadButton.A).Buttons);
    }

    [Fact]
    public void ComputersKeepTheirCoreMappingAndOnlySwitchButtonsOff()
    {
        var pad = new GamepadBindings(GameSystem.Amiga, new Dictionary<string, string> { ["y_action"] = "mouse_left", ["x_action"] = "none" });
        Assert.False(pad.Replaces(PadButton.Y));
        Assert.Equal(("y", ""), (pad.Label(PadButton.Y), pad.Label(PadButton.X)));
        Assert.Equal(NesButtons.None, pad.Assigned(PadButton.X).Buttons);
    }

    [Fact]
    public void ComputersOnlyLabelButtonsTheGameReceives()
    {
        static string Labels(GameSystem system, Dictionary<string, string>? overrides = null)
        {
            var pad = new GamepadBindings(system, overrides);
            return string.Join(' ', Enum.GetValues<PadButton>().Where(button => pad.Label(button).Length > 0 && pad.Label(button) != "dpad")
                .Select(button => $"{button}={pad.Label(button)}"));
        }
        Assert.Equal("A=b X=x R3=r3", Labels(GameSystem.Amiga));
        Assert.Equal("A=b R3=c64-keyboard", Labels(GameSystem.C64));
        Assert.Equal("A=b B=a X=x Start=start R3=r3", Labels(GameSystem.Amiga, new() { ["b_action"] = "n", ["start_action"] = "space" }));
        Assert.Equal("A=b Start=start Select=select R3=r3",
            Labels(GameSystem.C64, new() { ["start_key"] = "f1", ["select_key"] = "space", ["r3_action"] = "f3" }));
        Assert.Equal("A=b", Labels(GameSystem.C64, new() { ["r3_action"] = "none" }));
    }
}
