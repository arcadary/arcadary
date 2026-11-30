using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Xunit;

namespace Arcadary.Core.Tests;

public sealed class LanGameImportSessionTests
{
    [Fact]
    public async Task AddGamesAutoStartIsOptInAndPersistsAlongsideCatalogConsent()
    {
        var data = Directory.CreateTempSubdirectory("arcadary-add-games-");
        try
        {
            using var core = new NesCore(data.FullName);
            Assert.False(core.StartAddGamesAutomatically);

            var cancellation = TestContext.Current.CancellationToken;
            await core.SetCatalogConsentAsync(true, cancellation);
            core.StartAddGamesAutomatically = true;

            using var reopened = new NesCore(data.FullName);
            Assert.True(reopened.StartAddGamesAutomatically);
            Assert.True(reopened.CatalogConsent);
            await reopened.SetCatalogConsentAsync(false, cancellation);
            Assert.True(reopened.StartAddGamesAutomatically);
        }
        finally { data.Delete(recursive: true); }
    }

    [Fact]
    public void ReadsEveryIpv4AnswerFromTheNetworkResolver()
    {
        const string output = "steammachine.home: 192.168.1.7 -- link: wlan0\n                   192.168.1.8 -- link: 3\n";
        Assert.Equal(new[] { IPAddress.Parse("192.168.1.7"), IPAddress.Parse("192.168.1.8") },
            LanHostnameLookup.ReadAddresses(output));
    }

    [Theory]
    [InlineData("192.168.1.7", "192.168.1.7", "steammachine", 1)]
    [InlineData("192.168.1.7,192.168.1.8", "192.168.1.7", "steammachine.local", 2)]
    [InlineData("", "127.0.0.1", "192.168.1.7", 2)]
    public async Task PrefersNamesThatResolveOnlyToTheDevice(string shortNameAddresses, string localNameAddresses,
        string expectedHost, int expectedLookups)
    {
        string[] names = ["steammachine", "steammachine.local"];
        List<string> lookups = [];
        var url = await LanGameImportSession.ResolveAddressAsync(names, [IPAddress.Parse("192.168.1.7")],
            (name, _) =>
            {
                lookups.Add(name);
                var answers = name == names[0] ? shortNameAddresses : localNameAddresses;
                return Task.FromResult(Array.ConvertAll(answers.Split(',', StringSplitOptions.RemoveEmptyEntries), IPAddress.Parse));
            }, TestContext.Current.CancellationToken);

        Assert.Equal($"http://{expectedHost}:8080/", url.AbsoluteUri);
        Assert.Equal(names[..expectedLookups], lookups);
    }
}
