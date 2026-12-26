using System.Security.Cryptography;
using System.Text;

namespace Lim.Desktop.Updater;

public sealed class UpdateCheckerService : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string? _pinnedPublicKeyPem;

    public UpdateCheckerService(HttpClient? httpClient = null, string? pinnedPublicKeyPem = null)
    {
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _pinnedPublicKeyPem = pinnedPublicKeyPem;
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

        string json = await resp.Content.ReadAsStringAsync(ct);

        if (!string.IsNullOrWhiteSpace(_pinnedPublicKeyPem))
        {
            string? sigHeader = resp.Headers.TryGetValues("X-Lim-Catalog-Signature", out IEnumerable<string>? vals)
                ? vals.FirstOrDefault()
                : null;
            if (!VerifyCatalogSignature(json, sigHeader, _pinnedPublicKeyPem))
            {
                return new UpdatePlan(UpdatePlanKind.InvalidCatalog, null, [], "Chữ ký số catalog cập nhật không hợp lệ hoặc bị thiếu.");
            }
        }

        return DeltaUpdatePlanner.PlanFromCatalogJson(json, currentVersion);
    }

    public static bool VerifyCatalogSignature(string catalogJson, string? signatureBase64, string publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(signatureBase64) || string.IsNullOrWhiteSpace(publicKeyPem))
        {
            return false;
        }

        try
        {
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            byte[] data = Encoding.UTF8.GetBytes(catalogJson);
            byte[] sig = Convert.FromBase64String(signatureBase64.Trim());
            return ecdsa.VerifyData(data, sig, HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
