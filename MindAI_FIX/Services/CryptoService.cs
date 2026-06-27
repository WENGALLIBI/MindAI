using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MindAI.Services;

public sealed class CryptoService
{
    private readonly byte[] _key;

    public string KeyFilePath { get; }

    public CryptoService(string baseFolder)
    {
        KeyFilePath = Path.Combine(baseFolder, "mindai-security.key");
        Directory.CreateDirectory(baseFolder);
        if (!File.Exists(KeyFilePath))
        {
            var raw = RandomNumberGenerator.GetBytes(32);
            File.WriteAllText(KeyFilePath, Convert.ToBase64String(raw));
        }
        _key = Convert.FromBase64String(File.ReadAllText(KeyFilePath).Trim());
    }

    public string Encrypt(string plain)
    {
        if (string.IsNullOrWhiteSpace(plain)) return "";
        using var aes = Aes.Create();
        aes.Key = _key;
        aes.GenerateIV();
        using var enc = aes.CreateEncryptor();
        var bytes = Encoding.UTF8.GetBytes(plain);
        var cipher = enc.TransformFinalBlock(bytes, 0, bytes.Length);
        var pack = aes.IV.Concat(cipher).ToArray();
        return Convert.ToBase64String(pack);
    }

    public string Decrypt(string encrypted)
    {
        if (string.IsNullOrWhiteSpace(encrypted)) return "";
        try
        {
            var pack = Convert.FromBase64String(encrypted);
            var iv = pack.Take(16).ToArray();
            var cipher = pack.Skip(16).ToArray();
            using var aes = Aes.Create();
            aes.Key = _key;
            aes.IV = iv;
            using var dec = aes.CreateDecryptor();
            var plain = dec.TransformFinalBlock(cipher, 0, cipher.Length);
            return Encoding.UTF8.GetString(plain);
        }
        catch { return ""; }
    }
}
