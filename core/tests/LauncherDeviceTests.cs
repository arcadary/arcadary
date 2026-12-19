#nullable enable
using System;
using System.IO;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class LauncherDeviceTests : IDisposable
{
    private readonly DirectoryInfo _dmi = Directory.CreateTempSubdirectory("arcadary-dmi-");

    [Theory]
    [InlineData(null, "Valve", "Fremont", LauncherDevice.SteamMachine)]
    [InlineData("0", "Valve", "Fremont", LauncherDevice.SteamMachine)]
    [InlineData("1", null, null, LauncherDevice.SteamDeck)]
    [InlineData("1", "Valve", "Fremont", LauncherDevice.SteamMachine)]
    [InlineData(null, "Valve", "Other product", LauncherDevice.Other)]
    [InlineData(null, "Other vendor", "Fremont", LauncherDevice.Other)]
    [InlineData(null, "Valve", null, LauncherDevice.Other)]
    [InlineData(null, null, "Fremont", LauncherDevice.Other)]
    [InlineData(null, null, null, LauncherDevice.Other)]
    public void RecognisesSteamDevicesByEnvironmentAndHardware(string? steamDeck, string? vendor, string? product,
        LauncherDevice expected)
    {
        // The kernel ends each value with a newline.
        if (vendor is not null)
            File.WriteAllText(Path.Combine(_dmi.FullName, "sys_vendor"), vendor + "\n");
        if (product is not null)
            File.WriteAllText(Path.Combine(_dmi.FullName, "product_name"), product + "\n");
        Assert.Equal(expected, LauncherDevices.Detect(steamDeck, _dmi.FullName));
    }

    [Fact]
    public void UnreadableHardwareFilesMeanAnotherComputer()
    {
        Assert.Equal(LauncherDevice.Other, LauncherDevices.Detect(null, Path.Combine(_dmi.FullName, "missing")));
        // Reading a directory as a file fails the way a denied file does.
        _dmi.CreateSubdirectory("sys_vendor");
        Assert.Equal(LauncherDevice.Other, LauncherDevices.Detect(null, _dmi.FullName));
    }

    public void Dispose() => _dmi.Delete(recursive: true);
}
