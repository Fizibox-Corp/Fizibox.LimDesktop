namespace Lim.Desktop.Updater;

public sealed class UpdateCheckerService : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public UpdateCheckerService(HttpClient? httpClient = null)
    {
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public async Task<UpdatePlan> CheckAsync(string catalogUrl, string currentVersion, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(catalogUrl) || !Uri.TryCreate(catalogUrl, UriKind.Absolute, out _))
        {
            return new UpdatePlan(UpdatePlanKind.UpToDate, currentVersion, [], "Chưa cấu hình URL kiểm tra cập nhật.");
        }

        using HttpResponseMessage resp = await _http.GetAsync(catalogUrl, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return new UpdatePlan(UpdatePlanKind.InvalidCatalog, null, [], $"Máy chủ cập nhật trả mã HTTP {(int)resp.StatusCode}.");
        }

        string json = await resp.Content.ReadAsStringAsync(ct);
        return DeltaUpdatePlanner.PlanFromCatalogJson(json, currentVersion);
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
