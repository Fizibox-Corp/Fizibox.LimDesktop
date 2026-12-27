using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Lim.Desktop.Updater.Tests;

public sealed class UpdaterSecurityTests : IDisposable
{
    private readonly string _tempRoot;

    public UpdaterSecurityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "LimDesktopUpdaterTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void SafeDirectoryGuard_BlocksTraversalAbsoluteAndReservedDeviceNames()
    {
        Assert.True(SafeDirectoryGuard.IsSafeRelativeEntryPath("app/Lim.Desktop.dll", out _));
        Assert.False(SafeDirectoryGuard.IsSafeRelativeEntryPath("../evil.dll", out _));
        Assert.False(SafeDirectoryGuard.IsSafeRelativeEntryPath("sub/../../evil.dll", out _));
        Assert.False(SafeDirectoryGuard.IsSafeRelativeEntryPath("C:\\Windows\\evil.dll", out _));
        Assert.False(SafeDirectoryGuard.IsSafeRelativeEntryPath("app/CON.txt", out _));
        Assert.False(SafeDirectoryGuard.IsSafeRelativeEntryPath("NUL", out _));
        Assert.False(SafeDirectoryGuard.IsSafeRelativeEntryPath("COM1", out _));
    }

    [Fact]
    public void DeltaUpdatePlanner_SelectsShortestDeltaChain_AndFallsBackToFull()
    {
        string sha = new('a', 64);
        string catalog = $$"""
            {
              "latest": "0.1.2",
              "deltas": [
                { "from": "0.1.0", "version": "0.1.1", "file": "d1.zip", "sha256": "{{sha}}", "size": 100 },
                { "from": "0.1.1", "version": "0.1.2", "file": "d2.zip", "sha256": "{{sha}}", "size": 120 }
              ],
              "full": { "version": "0.1.2", "file": "full.zip", "sha256": "{{sha}}", "size": 5000 }
            }
            """;

        UpdatePlan deltaPlan = DeltaUpdatePlanner.PlanFromCatalogJson(catalog, "0.1.0");
        Assert.Equal(UpdatePlanKind.DeltaChain, deltaPlan.Kind);
        Assert.Equal(2, deltaPlan.Steps.Count);
        Assert.Equal("d1.zip", deltaPlan.Steps[0].FileName);
        Assert.Equal("d2.zip", deltaPlan.Steps[1].FileName);

        UpdatePlan fullFallback = DeltaUpdatePlanner.PlanFromCatalogJson(catalog, "0.0.1");
        Assert.Equal(UpdatePlanKind.FullPackage, fullFallback.Kind);
        Assert.Single(fullFallback.Steps);
        Assert.Equal("full.zip", fullFallback.Steps[0].FileName);

        UpdatePlan upToDate = DeltaUpdatePlanner.PlanFromCatalogJson(catalog, "0.1.2");
        Assert.Equal(UpdatePlanKind.UpToDate, upToDate.Kind);
    }

    [Fact]
    public async Task DeltaUpdatePlanner_VerifiesSha256_AndBlocksZipSlipOnExtract()
    {
        string goodZip = Path.Combine(_tempRoot, "good.zip");
        using (ZipArchive z = ZipFile.Open(goodZip, ZipArchiveMode.Create))
        {
            ZipArchiveEntry e = z.CreateEntry("app/hello.txt");
            await using StreamWriter sw = new(e.Open(), Encoding.UTF8);
            await sw.WriteAsync("lim-update-ok");
        }

        string realSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(goodZip))).ToLowerInvariant();
        Assert.True(await DeltaUpdatePlanner.VerifyFileSha256Async(goodZip, realSha));
        Assert.False(await DeltaUpdatePlanner.VerifyFileSha256Async(goodZip, new string('0', 64)));

        string extractDir = Path.Combine(_tempRoot, "extracted");
        DeltaUpdatePlanner.ExtractZipSafely(goodZip, extractDir);
        Assert.Equal("lim-update-ok", File.ReadAllText(Path.Combine(extractDir, "app", "hello.txt")));

        // ZipSlip archive must be rejected
        string evilZip = Path.Combine(_tempRoot, "evil.zip");
        using (ZipArchive z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            ZipArchiveEntry e = z.CreateEntry("../escape.txt");
            await using StreamWriter sw = new(e.Open(), Encoding.UTF8);
            await sw.WriteAsync("bad");
        }

        string evilDir = Path.Combine(_tempRoot, "evil_out");
        Assert.Throws<InvalidDataException>(() => DeltaUpdatePlanner.ExtractZipSafely(evilZip, evilDir));
    }

    [Fact]
    public async Task UpdateCheckerService_HandlesEmptyUrlAndValidCatalog()
    {
        using UpdateCheckerService emptyChecker = new();
        UpdatePlan emptyPlan = await emptyChecker.CheckAsync("", "0.1.0");
        Assert.Equal(UpdatePlanKind.UpToDate, emptyPlan.Kind);

        string sha = new('b', 64);
        string catalog = "{\"latest\":\"0.2.0\",\"full\":{\"version\":\"0.2.0\",\"file\":\"lim-0.2.0.zip\",\"sha256\":\"" + sha + "\",\"size\":1024}}";

        // Unsigned catalog must be rejected by default pinned-key checker
        using (HttpClient unsignedHttp = new(new StubHttpHandler(catalog, null)))
        using (UpdateCheckerService unsignedChecker = new(unsignedHttp))
        {
            UpdatePlan unsignedPlan = await unsignedChecker.CheckAsync("https://updates.example.com/catalog-v2.json", "0.1.0");
            Assert.Equal(UpdatePlanKind.InvalidCatalog, unsignedPlan.Kind);
        }

        // Signed catalog with matching pinned P-256 key succeeds
        using System.Security.Cryptography.ECDsa ecdsa = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        string pubPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        string sig = Convert.ToBase64String(ecdsa.SignData(Encoding.UTF8.GetBytes(catalog), System.Security.Cryptography.HashAlgorithmName.SHA256));
        using HttpClient http = new(new StubHttpHandler(catalog, sig));
        using UpdateCheckerService checker = new(http, pubPem);
        UpdatePlan plan = await checker.CheckAsync("https://updates.example.com/catalog-v2.json", "0.1.0");
        Assert.Equal(UpdatePlanKind.FullPackage, plan.Kind);
        Assert.Equal("0.2.0", plan.TargetVersion);
    }

    [Fact]
    public async Task Updater_RejectsHttpCatalogTraversalFileNamesAndDowngrade_AndComparesSemVer()
    {
        using UpdateCheckerService httpChecker = new();
        UpdatePlan httpPlan = await httpChecker.CheckAsync("http://updates.example.com/catalog-v2.json", "0.1.0");
        Assert.Equal(UpdatePlanKind.InvalidCatalog, httpPlan.Kind);

        string sha = new('c', 64);
        string traversalCatalog = "{\"latest\":\"0.2.0\",\"full\":{\"version\":\"0.2.0\",\"file\":\"..\\\\evil.zip\",\"sha256\":\"" + sha + "\",\"size\":1024}}";
        Assert.Equal(UpdatePlanKind.InvalidCatalog, DeltaUpdatePlanner.PlanFromCatalogJson(traversalCatalog, "0.1.0").Kind);

        string downgradeCatalog = "{\"latest\":\"0.3.0\",\"full\":{\"version\":\"0.2.0\",\"file\":\"lim-0.2.0.zip\",\"sha256\":\"" + sha + "\",\"size\":1024}}";
        Assert.Equal(UpdatePlanKind.InvalidCatalog, DeltaUpdatePlanner.PlanFromCatalogJson(downgradeCatalog, "0.1.0").Kind);

        Assert.True(DeltaUpdatePlanner.CompareVersions("v1.2.0", "1.2.0-beta.1") > 0);
        Assert.Equal(0, DeltaUpdatePlanner.CompareVersions("1.2.0+abc123", "v1.2.0"));

        using System.Security.Cryptography.ECDsa ecdsa = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        string pubPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        string payload = "{\"latest\":\"0.2.0\"}";
        string sig = Convert.ToBase64String(ecdsa.SignData(Encoding.UTF8.GetBytes(payload), System.Security.Cryptography.HashAlgorithmName.SHA256));
        Assert.True(UpdateCheckerService.VerifyCatalogSignature(payload, sig, pubPem));
        Assert.False(UpdateCheckerService.VerifyCatalogSignature(payload + " ", sig, pubPem));

        // Verify real production Key Vault sample signature against pinned release public key
        byte[] prodSampleBody = Convert.FromBase64String("eyJsYXRlc3QiOiIwLjAuMC10ZXN0IiwiZGVsdGFzIjpbXX0=");
        const string prodSampleSig = "w0P0PdiZ/8oVjiUYWx9taYZMJcWhzwjZMWW1AZjGchNVLaV/WIA/ELR3WJqTJ2YqziN03J8wq+qm9/3h/DEMgQ==";
        Assert.True(UpdateCheckerService.VerifyCatalogSignature(prodSampleBody, prodSampleSig, UpdateCheckerService.DefaultPinnedPublicKeyPem));

        byte[] tamperedBody = (byte[])prodSampleBody.Clone();
        tamperedBody[^1] ^= 0x01;
        Assert.False(UpdateCheckerService.VerifyCatalogSignature(tamperedBody, prodSampleSig, UpdateCheckerService.DefaultPinnedPublicKeyPem));
    }

    private sealed class StubHttpHandler(string json, string? signatureHeader) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage resp = new(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrEmpty(signatureHeader))
            {
                resp.Headers.TryAddWithoutValidation(UpdateCheckerService.SignatureHeaderName, signatureHeader);
            }
            return Task.FromResult(resp);
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }
}
