using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace FalconSoft.SqlDataApi.Security;

/// <summary>
/// Turns a presented API key into a <see cref="Caller"/>. Keys are compared by their SHA-256 hash in constant
/// time; the configuration may hold the key itself or only the hash. API keys are long random strings, so a
/// fast hash is enough (there is nothing to brute-force, unlike a password).
/// </summary>
public sealed class ApiKeyAuthenticator
{
    public const int MinimumKeyLength = 24;
    public const string HashPrefix = "sha256:";

    private readonly List<(byte[] Hash, Caller Caller)> _keys = [];

    public ApiKeyAuthenticator(IOptions<SqlDataApiOptions> options)
    {
        var index = 0;
        foreach (var key in options.Value.ApiKeys)
        {
            _keys.Add((ReadHash(key, index), Caller.FromApiKey(key)));
            index++;
        }
    }

    public int Count => _keys.Count;

    /// <summary>The caller that owns the key, or null when no configured key matches.</summary>
    public Caller? Authenticate(string? presentedKey)
    {
        if (string.IsNullOrEmpty(presentedKey))
        {
            return null;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(presentedKey));
        Caller? match = null;
        // No early exit: the time taken does not say which key (if any) matched.
        foreach (var (candidate, caller) in _keys)
        {
            if (CryptographicOperations.FixedTimeEquals(candidate, hash))
            {
                match ??= caller;
            }
        }

        return match;
    }

    /// <summary>A new random key: 32 bytes from the system generator, URL-safe.</summary>
    public static string GenerateKey() =>
        "sda_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The <c>KeyHash</c> value for a key.</summary>
    public static string HashKey(string key) =>
        HashPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static byte[] ReadHash(ApiKeyOptions key, int index)
    {
        var label = string.IsNullOrWhiteSpace(key.Name) ? $"ApiKeys[{index}]" : $"API key '{key.Name}'";
        var hasKey = !string.IsNullOrEmpty(key.Key);
        var hasHash = !string.IsNullOrWhiteSpace(key.KeyHash);
        if (hasKey == hasHash)
        {
            throw new InvalidOperationException($"{label}: set exactly one of Key and KeyHash.");
        }

        if (hasKey)
        {
            if (key.Key!.Length < MinimumKeyLength)
            {
                throw new InvalidOperationException(
                    $"{label}: the key is shorter than {MinimumKeyLength} characters. Generate one with the server's 'generate-key' command or 'openssl rand -hex 32'.");
            }

            return SHA256.HashData(Encoding.UTF8.GetBytes(key.Key));
        }

        var text = key.KeyHash!.Trim();
        if (!text.StartsWith(HashPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{label}: KeyHash must look like '{HashPrefix}<64 hex characters>'.");
        }

        try
        {
            var hash = Convert.FromHexString(text[HashPrefix.Length..]);
            if (hash.Length == SHA256.HashSizeInBytes)
            {
                return hash;
            }
        }
        catch (FormatException)
        {
        }

        throw new InvalidOperationException($"{label}: KeyHash must look like '{HashPrefix}<64 hex characters>'.");
    }
}
