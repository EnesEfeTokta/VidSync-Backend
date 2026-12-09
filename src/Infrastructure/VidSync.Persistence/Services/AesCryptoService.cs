using Microsoft.Extensions.Options;
using VidSync.Domain.Interfaces;
using VidSync.Persistence.Configurations;
using System.Security.Cryptography;

namespace VidSync.Persistence.Services;

public class AesCryptoService : ICryptoService
{
    private const string VersionPrefix = "v2:";
    private const int IvByteLength = 16;

    private readonly byte[] _key;
    private readonly byte[] _legacyIv;

    public AesCryptoService(IOptions<CryptoSettings> cryptoSettings)
    {
        if (cryptoSettings == null)
        {
            throw new ArgumentNullException(nameof(cryptoSettings));
        }

        _key = Convert.FromBase64String(cryptoSettings.Value.Key);
        _legacyIv = Convert.FromBase64String(cryptoSettings.Value.IV);

        if (_key.Length is not (16 or 24 or 32))
        {
            throw new ArgumentException("AES key must be 128, 192, or 256 bits.", nameof(cryptoSettings));
        }
        if (_legacyIv.Length != IvByteLength)
        {
            throw new ArgumentException("AES IV must be 128 bits (16 bytes).", nameof(cryptoSettings));
        }
    }

    public string Encrypt(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            throw new ArgumentNullException(nameof(plainText));
        }

        using var aes = Aes.Create();
        aes.Key = _key;
        aes.GenerateIV();

        using var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);
        using var ms = new MemoryStream();
        ms.Write(aes.IV, 0, aes.IV.Length);

        using (var cs = new CryptoStream(ms, encryptor, CryptoStreamMode.Write))
        using (var sw = new StreamWriter(cs))
        {
            sw.Write(plainText);
        }

        return VersionPrefix + Convert.ToBase64String(ms.ToArray());
    }

    public string Decrypt(string cipherText)
    {
        if (string.IsNullOrEmpty(cipherText))
        {
            throw new ArgumentNullException(nameof(cipherText));
        }

        if (cipherText.StartsWith(VersionPrefix, StringComparison.Ordinal))
        {
            var payload = Convert.FromBase64String(cipherText[VersionPrefix.Length..]);
            if (payload.Length <= IvByteLength)
            {
                throw new CryptographicException("Invalid encrypted payload.");
            }

            var iv = new byte[IvByteLength];
            Buffer.BlockCopy(payload, 0, iv, 0, IvByteLength);

            using var aes = Aes.Create();
            aes.Key = _key;
            aes.IV = iv;

            using var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);
            using var ms = new MemoryStream(payload, IvByteLength, payload.Length - IvByteLength);
            using var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
            using var sr = new StreamReader(cs);
            return sr.ReadToEnd();
        }

        // Legacy static-IV fallback for previously encrypted records.
        using (var aes = Aes.Create())
        {
            aes.Key = _key;
            aes.IV = _legacyIv;

            using var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);
            using var ms = new MemoryStream(Convert.FromBase64String(cipherText));
            using var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
            using var sr = new StreamReader(cs);
            return sr.ReadToEnd();
        }
    }
}
