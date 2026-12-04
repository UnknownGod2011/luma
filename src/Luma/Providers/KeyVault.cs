using System.Security.Cryptography;
using System.Text;
using Luma.Core;

namespace Luma.Providers;

/// <summary>
/// Stores each API key as its own DPAPI (CurrentUser) blob under %LOCALAPPDATA%\Luma\keys.
/// Plaintext exists only in memory for the duration of a request. Settings hold labels/masks only.
/// </summary>
public sealed class KeyVault
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Luma.ApiKey.v1");
    private readonly string _root;

    public KeyVault(string root = null)
    {
        _root = root ?? LumaPaths.Vault;
    }

    private string PathFor(ProviderId provider, string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Any(c => !char.IsAsciiLetterOrDigit(c)))
            throw new ArgumentException("Invalid key id.");
        return Path.Combine(_root, $"{provider.ToString().ToLowerInvariant()}-{id}.bin");
    }

    public void Store(ProviderId provider, string id, string secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) throw new ArgumentException("Empty key.");
        Directory.CreateDirectory(_root);
        var blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret.Trim()), Entropy, DataProtectionScope.CurrentUser);
        var path = PathFor(provider, id);
        File.WriteAllBytes(path + ".tmp", blob);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public string Read(ProviderId provider, string id)
    {
        var path = PathFor(provider, id);
        if (!File.Exists(path)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            Log.Warn($"A stored {provider} key could not be decrypted for this Windows user.");
            return null;
        }
    }

    public void Delete(ProviderId provider, string id)
    {
        var path = PathFor(provider, id);
        if (File.Exists(path)) File.Delete(path);
    }

    public bool Exists(ProviderId provider, string id) => File.Exists(PathFor(provider, id));

    public static string Mask(string secret)
    {
        secret = (secret ?? "").Trim();
        if (secret.Length <= 8) return "••••";
        return secret[..4] + "…" + secret[^4..];
    }
}
