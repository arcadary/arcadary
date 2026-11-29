using System;
using System.Security.Cryptography;

namespace Arcadary.Core;

public static class GameChecksum
{
    public static string Sha1(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(SHA1.HashData(bytes));
}
