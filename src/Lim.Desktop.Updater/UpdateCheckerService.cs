using System.Security.Cryptography;
using System.Text;

namespace Lim.Desktop.Updater;

public sealed class UpdateCheckerService : IDisposable
{
    public const string SignatureHeaderName = "X-Lim-Catalog-Signature";

    // Production Fizibox release signing public key ('lim-desktop-release', ECDSA P-256 / SHA-256).
    // Private key resides in an isolated Azure Key Vault HSM and is non-exportable.
    // Header X-Lim-Catalog-Signature carries base64 IEEE P1363 (R||S 64 bytes) over raw UTF-8 catalog bytes.
    public const string DefaultPinnedPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEAgHpPCpqnoWC3uJ8frWttKe+baUV
        CTTvp6YU2WnviWOY039jMJOsje46jLxnVM1oaQ+vePk16MD1MozTSIMYPQ==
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
