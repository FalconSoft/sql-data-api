using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace FalconSoft.SqlDataApi.Security;

/// <summary>
/// Encrypts the secrets of saved connections at rest (AES-256-GCM with the <c>SqlDataApi:EncryptionKey</c>
/// setting, a base64 32-byte key: <c>openssl rand -base64 32</c>). Stored values carry the <see cref="Prefix"/>;
/// a value without it is plain text that somebody typed into the file and is read as it is.
/// </summary>
public sealed class SecretProtector
{
    public const string ConfigurationKey = SqlDataApiOptions.SectionName + ":" + nameof(SqlDataApiOptions.EncryptionKey);
    public const string Prefix = "enc:v1:";

    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>Bound to the ciphertext, so a value copied from another purpose does not decrypt.</summary>
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("sql-data-api/connection-secret");

    private readonly byte[]? _key;

    public SecretProtector(IOptions<SqlDataApiOptions> options) : this(options.Value.EncryptionKey)
    {
    }

    public SecretProtector(string? base64Key)
    {
        if (string.IsNullOrWhiteSpace(base64Key))
        {
            return;
        }

        byte[] key;
        try
        {
            key = Convert.FromBase64String(base64Key.Trim());
        }
        catch (FormatException ex)
        {
            throw new ArgumentException($"{ConfigurationKey} must be a base64-encoded {KeySize}-byte key (openssl rand -base64 {KeySize})", nameof(base64Key), ex);
        }

        if (key.Length != KeySize)
        {
            throw new ArgumentException($"{ConfigurationKey} must decode to {KeySize} bytes, not {key.Length} (openssl rand -base64 {KeySize})", nameof(base64Key));
        }

        _key = key;
    }

    /// <summary>False when no key is configured: nothing can be encrypted or decrypted.</summary>
    public bool Enabled => _key is not null;

    public static bool IsProtected(string? value) =>
        value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>A new key for <see cref="ConfigurationKey"/>.</summary>
    public static string GenerateKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeySize));

    /// <summary>
    /// The value to store for a secret: null for none, the same value when it is already protected, otherwise
    /// <c>enc:v1:</c> + base64(nonce | tag | ciphertext).
    /// </summary>
    /// <exception cref="SqlDataApiException">No key is configured: a secret is never written in plain text.</exception>
    public string? Protect(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return null;
        }

        if (IsProtected(secret))
        {
            return secret;
        }

        if (_key is null)
        {
            throw SqlDataApiException.Conflict(
                $"The server has no {ConfigurationKey}, so it cannot store a password or a connection string. Configure the key (openssl rand -base64 {KeySize}) and try again.");
        }

        var plain = Encoding.UTF8.GetBytes(secret);
        var packed = new byte[NonceSize + TagSize + plain.Length];
        var nonce = packed.AsSpan(0, NonceSize);
        var tag = packed.AsSpan(NonceSize, TagSize);
        var cipher = packed.AsSpan(NonceSize + TagSize);
        RandomNumberGenerator.Fill(nonce);
        using (var aes = new AesGcm(_key, TagSize))
        {
            aes.Encrypt(nonce, plain, cipher, tag, Purpose);
        }

        return Prefix + Convert.ToBase64String(packed);
    }

    /// <summary>The secret behind a stored value; plain text comes back unchanged.</summary>
    /// <exception cref="SqlDataApiException">The value cannot be decrypted (no key, another key, or corrupt).</exception>
    public string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored) || !IsProtected(stored))
        {
            return stored;
        }

        if (_key is null)
        {
            throw SqlDataApiException.Conflict(
                $"A saved connection secret is encrypted but {ConfigurationKey} is not configured on the server.");
        }

        try
        {
            var packed = Convert.FromBase64String(stored[Prefix.Length..]);
            if (packed.Length < NonceSize + TagSize)
            {
                throw new CryptographicException("The stored value is too short.");
            }

            var plain = new byte[packed.Length - NonceSize - TagSize];
            using (var aes = new AesGcm(_key, TagSize))
            {
                aes.Decrypt(packed.AsSpan(0, NonceSize), packed.AsSpan(NonceSize + TagSize), packed.AsSpan(NonceSize, TagSize), plain, Purpose);
            }

            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw SqlDataApiException.Conflict(
                $"A saved connection secret cannot be decrypted ({ConfigurationKey} changed or the stored value is corrupt). Save the connection again with its password.");
        }
    }
}
