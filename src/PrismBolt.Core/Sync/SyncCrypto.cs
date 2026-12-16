using System.Security.Cryptography;
using System.Text;

namespace PrismBolt.Core.Sync;

public sealed class SyncCryptoException : Exception
{
    public SyncCryptoException(string message)
        : base(message)
    {
    }

    public SyncCryptoException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Passphrase-based encryption for sync bundles. PBKDF2-SHA256 derives a 256-bit key
/// from a per-bundle random salt; AES-256-GCM authenticates every byte of the payload.
/// No plaintext sync data or derived key is ever written to disk.
/// </summary>
public static class SyncCrypto
{
    public const int DefaultIterations = 210_000;
    public const int MinIterations = 50_000;
    public const int MaxIterations = 2_000_000;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes("PrismBolt.Sync.v1");

    public static SyncEnvelope Encrypt(
        SyncBundle bundle,
        string passphrase,
        string deviceId = "",
        string deviceName = "",
        int iterations = DefaultIterations)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentException.ThrowIfNullOrWhiteSpace(passphrase);
        iterations = Math.Clamp(iterations, MinIterations, MaxIterations);

        var plaintext = Encoding.UTF8.GetBytes(SyncJson.Serialize(bundle));
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var key = DeriveKey(passphrase, salt, iterations);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];

        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }

        return new SyncEnvelope
        {
            Iterations = iterations,
            Salt = Convert.ToBase64String(salt),
            Nonce = Convert.ToBase64String(nonce),
            Ciphertext = Convert.ToBase64String(ciphertext),
            Tag = Convert.ToBase64String(tag),
            DeviceId = deviceId,
            DeviceName = deviceName,
            WrittenAtUtc = DateTimeOffset.UtcNow,
        };
    }

    public static string EncryptToJson(
        SyncBundle bundle,
        string passphrase,
        string deviceId = "",
        string deviceName = "",
        int iterations = DefaultIterations) =>
        SyncJson.Serialize(Encrypt(bundle, passphrase, deviceId, deviceName, iterations));

    public static SyncBundle Decrypt(SyncEnvelope envelope, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(passphrase);

        if (envelope.Version != SyncEnvelope.CurrentVersion)
        {
            throw new SyncCryptoException($"Unsupported sync bundle version {envelope.Version}.");
        }

        if (!string.Equals(envelope.Kdf, SyncEnvelope.KdfName, StringComparison.Ordinal)
            || !string.Equals(envelope.Cipher, SyncEnvelope.CipherName, StringComparison.Ordinal))
        {
            throw new SyncCryptoException("The sync bundle uses an unsupported encryption scheme.");
        }

        if (envelope.Iterations is < MinIterations or > MaxIterations)
        {
            throw new SyncCryptoException("The sync bundle has an invalid key-derivation iteration count.");
        }

        byte[] salt;
        byte[] nonce;
        byte[] ciphertext;
        byte[] tag;
        try
        {
            salt = Convert.FromBase64String(envelope.Salt);
            nonce = Convert.FromBase64String(envelope.Nonce);
            ciphertext = Convert.FromBase64String(envelope.Ciphertext);
            tag = Convert.FromBase64String(envelope.Tag);
        }
        catch (FormatException ex)
        {
            throw new SyncCryptoException("The sync bundle is malformed.", ex);
        }

        if (salt.Length != SaltSize || nonce.Length != NonceSize || tag.Length != TagSize)
        {
            throw new SyncCryptoException("The sync bundle is malformed.");
        }

        var key = DeriveKey(passphrase, salt, envelope.Iterations);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData);
        }
        catch (CryptographicException ex)
        {
            throw new SyncCryptoException("The sync passphrase is incorrect, or the sync bundle was modified.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        try
        {
            var bundle = SyncJson.Deserialize<SyncBundle>(Encoding.UTF8.GetString(plaintext));
            return bundle ?? throw new SyncCryptoException("The sync bundle is empty.");
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new SyncCryptoException("The sync bundle does not contain valid data.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static SyncBundle DecryptFromJson(string json, string passphrase)
    {
        SyncEnvelope? envelope;
        try
        {
            envelope = SyncJson.Deserialize<SyncEnvelope>(json);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new SyncCryptoException("The sync bundle is not valid JSON.", ex);
        }

        return Decrypt(
            envelope ?? throw new SyncCryptoException("The sync bundle is empty."),
            passphrase);
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            32);
}
