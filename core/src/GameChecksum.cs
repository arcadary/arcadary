using System;
using System.Security.Cryptography;

namespace Arcadary.Core;

public static class GameChecksum
{
    public static string Sha1(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(SHA1.HashData(bytes));

    internal static bool IsSha1(string? value) => value?.Length == 40 &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static string ValidateSha1(string sha1)
    {
        if (!IsSha1(sha1))
            throw new ArgumentException("Expected a lowercase SHA-1 checksum.", nameof(sha1));
        return sha1;
    }
}
