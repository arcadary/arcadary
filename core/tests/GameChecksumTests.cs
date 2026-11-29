using Xunit;

namespace Arcadary.Core.Tests;

public sealed class GameChecksumTests
{
    [Fact]
    public void Sha1MatchesKnownBytes()
    {
        Assert.Equal("a9993e364706816aba3e25717850c26c9cd0d89d", GameChecksum.Sha1("abc"u8));
    }
}
