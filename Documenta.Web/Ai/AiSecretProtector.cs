using System.Security.Cryptography;
using System.Text;

namespace Documenta.Web.Ai;

/// <summary>
/// Encrypts and decrypts tenant BYOAI API keys at rest using AES-256-GCM authenticated encryption.
/// </summary>
public sealed class AiSecretProtector
{
    private const string Prefix = "v1:";
    private static readonly byte[] HkdfSalt = "Documenta.GatePass.BYOAI.Salt.v1"u8.ToArray();
    private static readonly byte[] HkdfInfo = "Documenta.GatePass.BYOAI.ApiKey.AES256GCM"u8.ToArray();

    private readonly byte[] _key;

    public AiSecretProtector(byte[] masterKeyMaterial)
    {
        ArgumentNullException.ThrowIfNull(masterKeyMaterial);
        if (masterKeyMaterial.Length < 16)
        {
            throw new ArgumentException("Master key material must be at least 16 bytes.", nameof(masterKeyMaterial));
        }

        _key = HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKeyMaterial, outputLength: 32, HkdfSalt, HkdfInfo);
    }

    public static AiSecretProtector FromOptions(AiPreVerificationOptions aiOptions, byte[] fallbackJwtSigningKeyBytes)
    {
        if (!string.IsNullOrWhiteSpace(aiOptions.EncryptionKey))
        {
            var keyBytes = Encoding.UTF8.GetBytes(aiOptions.EncryptionKey.Trim());
            if (keyBytes.Length >= 16)
            {
                return new AiSecretProtector(keyBytes);
            }
        }

        return new AiSecretProtector(fallbackJwtSigningKeyBytes);
    }

    public (string? Encrypted, string? Hint) Protect(string? plaintext)
    {
        if (string.IsNullOrWhiteSpace(plaintext))
        {
            return (null, null);
        }

        var trimmed = plaintext.Trim();
        var plainBytes = Encoding.UTF8.GetBytes(trimmed);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];

        using (var aes = new AesGcm(_key, tagSizeInBytes: 16))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag);
        }

        var encoded = string.Concat(
            Prefix,
            Convert.ToBase64String(nonce),
            ":",
            Convert.ToBase64String(tag),
            ":",
            Convert.ToBase64String(cipher));

        return (encoded, BuildHint(trimmed));
    }

    public string? Unprotect(string? encrypted)
    {
        if (string.IsNullOrWhiteSpace(encrypted))
        {
            return null;
        }

        if (!encrypted.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new CryptographicException("Unsupported secret envelope format.");
        }

        var parts = encrypted[Prefix.Length..].Split(':');
        if (parts.Length != 3)
        {
            throw new CryptographicException("Malformed secret envelope.");
        }

        var nonce = Convert.FromBase64String(parts[0]);
        var tag = Convert.FromBase64String(parts[1]);
        var cipher = Convert.FromBase64String(parts[2]);
        var plain = new byte[cipher.Length];

        using (var aes = new AesGcm(_key, tagSizeInBytes: 16))
        {
            aes.Decrypt(nonce, cipher, tag, plain);
        }

        return Encoding.UTF8.GetString(plain);
    }

    public static string BuildHint(string secret)
    {
        if (secret.Length <= 4)
        {
            return "••••";
        }

        var tail = secret[^4..];
        if (secret.Length >= 10)
        {
            return $"{secret[..3]}…{tail}";
        }

        return $"••••{tail}";
    }
}
