using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

public static class PasswordCrypto
{
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 210_000, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256$210000${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }

    public static bool Verify(string password, string encoded)
    {
        try
        {
            var pieces = encoded.Split('$');
            if (pieces.Length != 4 || pieces[0] != "pbkdf2-sha256") return false;
            var salt = Convert.FromBase64String(pieces[2]);
            var expected = Convert.FromBase64String(pieces[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, int.Parse(pieces[1]), HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }
}

public sealed class LocalTokenService(string signingKey)
{
    private readonly byte[] key = Encoding.UTF8.GetBytes(signingKey);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Create(string userId)
    {
        var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }, JsonOptions));
        var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new { sub = userId, exp = DateTimeOffset.UtcNow.AddHours(8).ToUnixTimeSeconds() }, JsonOptions));
        var input = $"{header}.{payload}";
        return $"{input}.{Encode(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(input)))}";
    }

    public string? Validate(string token)
    {
        try
        {
            var parts = token.Split('.');
            if (parts.Length != 3) return null;
            var input = $"{parts[0]}.{parts[1]}";
            var expected = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(input));
            if (!CryptographicOperations.FixedTimeEquals(expected, Decode(parts[2]))) return null;
            using var payload = JsonDocument.Parse(Decode(parts[1]));
            if (payload.RootElement.GetProperty("exp").GetInt64() <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
            return payload.RootElement.GetProperty("sub").GetString();
        }
        catch { return null; }
    }

    private static string Encode(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] Decode(string data) => Convert.FromBase64String(data.Replace('-', '+').Replace('_', '/') + new string('=', (4 - data.Length % 4) % 4));
}

record LoginRequest(string Email, string Password);
record LoginResponse(string Token, object User);
