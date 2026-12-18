using System.Security.Cryptography;
using System.Text;

namespace UnTaskAlert.Core.Services;

public interface IPatProtector
{
    bool IsConfigured { get; }
    string Protect(string plaintextPat);
    string Unprotect(string protectedPat);
}

public sealed class AesGcmPatProtector : IPatProtector
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[]? _key;

    public AesGcmPatProtector(string? encryptionKey)
    {
        if (!string.IsNullOrWhiteSpace(encryptionKey))
        {
            _key = SHA256.HashData(Encoding.UTF8.GetBytes(encryptionKey.Trim()));
        }
    }

    public bool IsConfigured => _key is { Length: 32 };

    public string Protect(string plaintextPat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintextPat);
        if (!IsConfigured)
        {
            throw new InvalidOperationException("PatEncryptionKey is not configured. Cannot store personal access tokens safely.");
        }

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintextPat.Trim());
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(_key!, TagSize);
        aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        var payload = new byte[NonceSize + TagSize + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, NonceSize);
        Buffer.BlockCopy(tag, 0, payload, NonceSize, TagSize);
        Buffer.BlockCopy(ciphertext, 0, payload, NonceSize + TagSize, ciphertext.Length);

        return Convert.ToBase64String(payload);
    }

    public string Unprotect(string protectedPat)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedPat);
        if (!IsConfigured)
        {
            throw new InvalidOperationException("PatEncryptionKey is not configured. Cannot decrypt personal access tokens.");
        }

        var payload = Convert.FromBase64String(protectedPat);
        if (payload.Length < NonceSize + TagSize + 1)
        {
            throw new CryptographicException("Invalid protected PAT payload.");
        }

        var nonce = payload.AsSpan(0, NonceSize);
        var tag = payload.AsSpan(NonceSize, TagSize);
        var ciphertext = payload.AsSpan(NonceSize + TagSize);
        var plaintextBytes = new byte[ciphertext.Length];

        using var aes = new AesGcm(_key!, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintextBytes);

        return Encoding.UTF8.GetString(plaintextBytes);
    }
}
