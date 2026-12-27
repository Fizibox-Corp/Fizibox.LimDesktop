using System.Security.Cryptography;
using System.Text;

namespace Lim.Desktop.Updater;

public sealed class UpdateCheckerService : IDisposable
{
    public const string SignatureHeaderName = "X-Lim-Catalog-Signature";

    // PLACEHOLDER fail-closed public key (intentionally invalid P-256 point until replaced with
    // the real production 'lim-desktop-release' ECDSA P-256 public key from Azure Key Vault).
    // Server signs raw catalog-v2 UTF-8 bytes using ECDSA P-256 / SHA-256 IEEE P1363 (R||S 64 bytes),
    // base64-encoded in the X-Lim-Catalog-Signature header — matching .NET ECDsa.VerifyData default format.
    public const string DefaultPinnedPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEfX8hX1v0H7fX6hJ2gJ3m4p7r8s9t
        0u1v2w3x4y5z6A7B8C9D0E1F2G3H4I5J6K7L8M9N0O1P2Q3R4S5T6U7V8W==
        -----END PUBLIC KEY-----
        """;

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _pinnedPublicKeyPem;

    public UpdateCheckerService(HttpClient? httpClient = null, string? pinnedPublicKeyPem = null)
    {
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _pinnedPublicKeyPem = string.IsNullOrWhiteSpace(pinnedPublicKeyPem)
            ? DefaultPinnedPublicKeyPem
            : pinnedPublicKeyPem;
    }

    public async Task<UpdatePlan> CheckAsync(string catalogUrl, string currentVersion, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(catalogUrl) || !Uri.TryCreate(catalogUrl.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return new UpdatePlan(UpdatePlanKind.UpToDate, currentVersion, [], "Chưa cấu hình URL kiểm tra cập nhật.");
        }

        bool isHttps = uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        bool isLoopbackHttp = uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && uri.IsLoopback;
        if (!isHttps && !isLoopbackHttp)
        {
            return new UpdatePlan(UpdatePlanKind.InvalidCatalog, null, [], "URL catalog cập nhật bắt buộc dùng HTTPS.");
        }

        using HttpResponseMessage resp = await _http.GetAsync(uri, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return new UpdatePlan(UpdatePlanKind.InvalidCatalog, null, [], $"Máy chủ cập nhật trả mã HTTP {(int)resp.StatusCode}.");
        }

        // Verify detached ECDSA P-256 signature over exact raw response bytes before parsing JSON
        byte[] rawBytes = await resp.Content.ReadAsByteArrayAsync(ct);
        string? sigHeader = resp.Headers.TryGetValues(SignatureHeaderName, out IEnumerable<string>? vals)
            ? vals.FirstOrDefault()
            : null;
        if (!VerifyCatalogSignature(rawBytes, sigHeader, _pinnedPublicKeyPem))
        {
            return new UpdatePlan(UpdatePlanKind.InvalidCatalog, null, [], $"Chữ ký số catalog ({SignatureHeaderName}) không hợp lệ hoặc bị thiếu.");
        }

        string json = Encoding.UTF8.GetString(rawBytes);
        return DeltaUpdatePlanner.PlanFromCatalogJson(json, currentVersion);
    }

    public static bool VerifyCatalogSignature(byte[] rawCatalogBytes, string? signatureBase64, string publicKeyPem)
    {
        if (rawCatalogBytes is not { Length: > 0 } ||
            string.IsNullOrWhiteSpace(signatureBase64) ||
            string.IsNullOrWhiteSpace(publicKeyPem))
        {
            return false;
        }

        try
        {
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            byte[] sig = Convert.FromBase64String(signatureBase64.Trim());
            return ecdsa.VerifyData(rawCatalogBytes, sig, HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }

    public static bool VerifyCatalogSignature(string catalogJson, string? signatureBase64, string publicKeyPem) =>
        VerifyCatalogSignature(Encoding.UTF8.GetBytes(catalogJson ?? string.Empty), signatureBase64, publicKeyPem);

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
