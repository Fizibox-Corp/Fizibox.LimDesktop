using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lim.Desktop.Core.Config;

namespace Lim.Desktop.Core.Security;

public interface ISecretStore
{
    string? Get(string key);
    void Set(string key, string value);
    void Remove(string key);
}

public sealed class DpapiSecretStore : ISecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Fizibox.LimDesktop.Secrets.v1");
    private readonly string _filePath;
    private readonly object _gate = new();

    public DpapiSecretStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(AppPaths.DataRoot, "secrets.dpapi");
    }

    public string? Get(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            Dictionary<string, string> map = ReadMapUnsafe();
            return map.TryGetValue(key, out string? value) ? value : null;
        }
    }

    public void Set(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            Dictionary<string, string> map = ReadMapUnsafe();
            map[key] = value;
            WriteMapUnsafe(map);
        }
    }

    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            Dictionary<string, string> map = ReadMapUnsafe();
            if (map.Remove(key))
            {
                WriteMapUnsafe(map);
            }
        }
    }

    private Dictionary<string, string> ReadMapUnsafe()
    {
        if (!File.Exists(_filePath))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        byte[]? plain = null;
        try
        {
            byte[] cipher = File.ReadAllBytes(_filePath);
            plain = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(plain)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    private void WriteMapUnsafe(Dictionary<string, string> map)
    {
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(map);
        try
        {
            byte[] cipher = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            string tempPath = _filePath + ".tmp";
            File.WriteAllBytes(tempPath, cipher);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
