using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Claims.Infrastructure.Security;

public sealed class PiiEncryptionOptions
{
    public const string Section = "PiiEncryption";

    /// <summary>The id of the key used for new writes.</summary>
    public string ActiveKeyId { get; set; } = string.Empty;

    /// <summary>Key id to base64 encoded 256-bit key. Keep retired keys here until their data has been rewritten.</summary>
    public Dictionary<string, string> Keys { get; set; } = [];
}

public interface IPiiProtector
{
    string Protect(string plaintext);

    string Unprotect(string protectedValue);
}

/// <summary>
/// AES-256-GCM column encryption. Stored format: v1.keyId.base64(nonce | tag | ciphertext). The key id is
/// authenticated, so a value cannot be re-labelled to a different key.
/// </summary>
public sealed class AesGcmPiiProtector : IPiiProtector
{
    private const string Prefix = "v1";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly Dictionary<string, byte[]> _keys;
    private readonly string _activeKeyId;

    public AesGcmPiiProtector(IOptions<PiiEncryptionOptions> options)
    {
        _activeKeyId = options.Value.ActiveKeyId;
        _keys = options.Value.Keys.ToDictionary(k => k.Key, k => Convert.FromBase64String(k.Value));

        if (_keys.Any(k => k.Value.Length != 32 || k.Key.Contains('.', StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("PiiEncryption keys must be 256 bits, base64 encoded, with ids that do not contain a dot.");
        }

        if (!_keys.ContainsKey(_activeKeyId))
        {
            throw new InvalidOperationException("PiiEncryption:ActiveKeyId must name one of PiiEncryption:Keys.");
        }
    }

    public string Protect(string plaintext)
    {
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var output = new byte[NonceSize + TagSize + plain.Length];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(_keys[_activeKeyId], TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(NonceSize + TagSize), output.AsSpan(NonceSize, TagSize), Encoding.UTF8.GetBytes(_activeKeyId));
        return $"{Prefix}.{_activeKeyId}.{Convert.ToBase64String(output)}";
    }

    public string Unprotect(string protectedValue)
    {
        var parts = protectedValue.Split('.', 3);
        if (parts.Length != 3 || parts[0] != Prefix || !_keys.TryGetValue(parts[1], out var key))
        {
            throw new CryptographicException("The protected value has an unknown format or key id.");
        }

        var input = Convert.FromBase64String(parts[2]);
        var plain = new byte[input.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(input.AsSpan(0, NonceSize), input.AsSpan(NonceSize + TagSize), input.AsSpan(NonceSize, TagSize), plain, Encoding.UTF8.GetBytes(parts[1]));
        return Encoding.UTF8.GetString(plain);
    }
}
