using System.Buffers.Binary;
using System.Security.Cryptography;

namespace IdentityServerProject.Admin.IntegrationTests.Accounts;

/// <summary>Works out the code an authenticator app would show (RFC 6238).</summary>
internal static class Totp
{
    public static string CodeFor(string sharedKey)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        string bits = string.Concat(sharedKey.Replace(" ", "").ToUpperInvariant()
            .Select(letter => Convert.ToString(alphabet.IndexOf(letter), 2).PadLeft(5, '0')));
        byte[] key = bits.Chunk(8).Where(chunk => chunk.Length == 8)
            .Select(chunk => Convert.ToByte(new string(chunk), 2)).ToArray();

        byte[] counter = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        byte[] hash = HMACSHA1.HashData(key, counter);
        int offset = hash[^1] & 0xF;
        int value = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(offset)) & 0x7FFFFFFF;
        return (value % 1_000_000).ToString("D6");
    }

    /// <summary>A code that is wrong now and for the few minutes either side that Identity allows.</summary>
    public static string WrongCodeFor(string sharedKey) =>
        ((int.Parse(CodeFor(sharedKey)) + 500_000) % 1_000_000).ToString("D6");
}
