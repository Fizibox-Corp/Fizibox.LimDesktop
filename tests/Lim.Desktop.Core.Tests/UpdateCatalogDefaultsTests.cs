using System.Text.Json;
using Lim.Desktop.Core.Config;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class UpdateCatalogDefaultsTests
{
    [Fact]
    public void Mac_dinh_tro_toi_catalog_https_cua_Fizibox_Luna_va_tu_kiem_tra()
    {
        AppSettings settings = new();

        Assert.Equal(AppSettings.DefaultUpdateCatalogUrl, settings.UpdateCatalogUrl);
        Assert.True(settings.AutoCheckForUpdates);
        Uri uri = new(AppSettings.DefaultUpdateCatalogUrl);
        Assert.Equal("https", uri.Scheme);
        Assert.Equal("luna.fizibox.com", uri.Host);
    }

    [Fact]
    public void Cai_dat_cu_luu_url_rong_van_doc_duoc_va_giu_tu_kiem_tra()
    {
        AppSettings? old = JsonSerializer.Deserialize<AppSettings>("""{"UpdateCatalogUrl":""}""");

        Assert.NotNull(old);
        Assert.Equal(string.Empty, old.UpdateCatalogUrl);
        Assert.True(old.AutoCheckForUpdates);
    }
}