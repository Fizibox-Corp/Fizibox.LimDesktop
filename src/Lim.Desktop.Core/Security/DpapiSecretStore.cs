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

    void SetMany(IReadOnlyDictionary<string, string?> entries)
    {
        foreach (KeyValuePair<string, string?> pair in entries)
        {
            if (pair.Value is null)
            {
                Remove(pair.Key);
            }
            else
            {
                Set(pair.Key, pair.Value);
            }
        }
    }
}

public sealed class SecretStoreCorruptedException : IOException
{
    public SecretStoreCorruptedException(string message, string? backupPath, Exception innerException)
        : base(message, innerException)
    {
        BackupPath = backupPath;
    }

    public string? BackupPath { get; }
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
            if (!TryReadMapUnsafe(out Dictionary<string, string> map, out _))
            {
                return null;
            }

            return map.TryGetValue(key, out string? value) ? value : null;
        }
    }

    public void Set(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            Dictionary<string, string> map = ReadMapStrictUnsafe();
            map[key] = value;
            WriteMapUnsafe(map);
        }
    }

    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            Dictionary<string, string> map = ReadMapStrictUnsafe();
            if (map.Remove(key))
            {
                WriteMapUnsafe(map);
            }
        }
    }

    public void SetMany(IReadOnlyDictionary<string, string?> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_gate)
        {
            Dictionary<string, string> map = ReadMapStrictUnsafe();
            foreach (KeyValuePair<string, string?> pair in entries)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
                if (pair.Value is null)
                {
                    map.Remove(pair.Key);
                }
                else
                {
                    map[pair.Key] = pair.Value;
                }
            }

            WriteMapUnsafe(map);
        }
    }

    private Dictionary<string, string> ReadMapStrictUnsafe()
    {
        if (TryReadMapUnsafe(out Dictionary<string, string> map, out Exception? error))
        {
            return map;
        }

        string? backupPath = BackupCorruptedFileUnsafe();
        throw new SecretStoreCorruptedException(
            "Kho bí mật DPAPI bị hỏng hoặc không thể giải mã. Đã sao lưu tệp gốc để tránh mất dữ liệu.",
            backupPath,
            error ?? new InvalidDataException("Không thể đọc kho bí mật."));
    }

    private bool TryReadMapUnsafe(out Dictionary<string, string> map, out Exception? error)
    {
        error = null;
        if (!File.Exists(_filePath))
        {
            map = new Dictionary<string, string>(StringComparer.Ordinal);
            return true;
        }

        byte[]? plain = null;
        try
        {
            byte[] cipher = File.ReadAllBytes(_filePath);
            plain = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
            Dictionary<string, string>? parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(plain);
            if (parsed is null)
            {
                error = new InvalidDataException("Nội dung kho bí mật rỗng hoặc không hợp lệ.");
                map = new Dictionary<string, string>(StringComparer.Ordinal);
                return false;
            }

            map = new Dictionary<string, string>(parsed, StringComparer.Ordinal);
            return true;
        }
        catch (Exception ex)
        {
            error = ex;
            map = new Dictionary<string, string>(StringComparer.Ordinal);
            return false;
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    public bool IsStoreCorrupted()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                return false;
            }

            return !TryReadMapUnsafe(out _, out _);
        }
    }

    public string ResetCorruptedStore()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                throw new InvalidOperationException("Không tìm thấy tệp kho bí mật để đặt lại.");
            }

            if (TryReadMapUnsafe(out _, out _))
            {
                throw new InvalidOperationException("Kho bí mật vẫn đang hoạt động bình thường — chỉ cho phép đặt lại khi tệp thật sự bị hỏng.");
            }

            string? backupPath = BackupCorruptedFileUnsafe();
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
            {
                throw new IOException("Không thể sao lưu tệp kho bí mật bị hỏng — đã dừng thao tác để tránh mất dữ liệu.");
            }

            File.Delete(_filePath);
            return backupPath;
        }
    }

    private string? BackupCorruptedFileUnsafe()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            string backupPath = $"{_filePath}.corrupt.{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.bak";
            File.Copy(_filePath, backupPath, overwrite: true);
            return backupPath;
        }
        catch
        {
            return null;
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
            string tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(tempPath, cipher);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
