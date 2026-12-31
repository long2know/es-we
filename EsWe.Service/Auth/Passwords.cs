using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace EsWe.Service;

internal static class Passwords
{
    private const int Memory = 65_536;
    private const int Iterations = 3;
    private const int Parallelism = 4;
    private static readonly SemaphoreSlim WorkSlots = new(2);

    internal static async Task<string> HashAsync(string password, CancellationToken ct)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = await DeriveAsync(password, salt, Memory, Iterations, Parallelism, 32, ct);
        return $"$argon2id$v=19$m={Memory},t={Iterations},p={Parallelism}${Base64Url.EncodeToString(salt)}${Base64Url.EncodeToString(hash)}";
    }

    internal static async Task<bool> VerifyAsync(string? encoded, string password, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(encoded) || encoded.Length > 2048 || password.Length == 0 ||
            encoded.Split('$') is not ["", "argon2id", "v=19", var parameters, var saltText, var hashText] ||
            parameters.Split(',') is not [var m, var t, var p] ||
            !Parameter(m, 'm', out var memory) || !Parameter(t, 't', out var passes) || !Parameter(p, 'p', out var lanes) ||
            lanes is < 1 or > 64 || memory < 8 * lanes || memory > 262_144 || passes is < 1 or > 16)
            return false;

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Decode(saltText);
            expected = Decode(hashText);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length < 8 || expected.Length is < 4 or > 512)
            return false;

        var actual = await DeriveAsync(password, salt, memory, passes, lanes, expected.Length, ct);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static bool Parameter(string field, char name, out int value)
    {
        value = 0;
        return field.Length > 2 && field[0] == name && field[1] == '=' &&
            int.TryParse(field.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    // Original Node hashes use unpadded base64url; older Argon2 PHC strings use ordinary base64.
    private static byte[] Decode(string value) =>
        Base64Url.DecodeFromChars(value.TrimEnd('=').Replace('+', '-').Replace('/', '_'));

    private static async Task<byte[]> DeriveAsync(string password, byte[] salt, int memory, int passes,
        int lanes, int length, CancellationToken ct)
    {
        await WorkSlots.WaitAsync(ct);
        var message = Encoding.UTF8.GetBytes(password);
        try
        {
            using var argon = new Argon2id(message)
            {
                Salt = salt,
                MemorySize = memory,
                Iterations = passes,
                DegreeOfParallelism = lanes
            };
            return await argon.GetBytesAsync(length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(message);
            WorkSlots.Release();
        }
    }
}
