using System.IO.Compression;
using System.Text;
using Lim.Desktop.Core.Search;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class DocumentSearchTests
{
    [Fact]
    public async Task SearchIndex_MatchesVietnameseDiacriticsAndRanksFrequentlyOpenedFirst()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"lim-doc-idx-{Guid.NewGuid():N}.db");
        try
        {
            DocumentSearchIndex index = new(dbPath);
            await index.InitializeAsync();

            await index.UpsertBatchAsync(
            [
                new DocumentIndexEntry(@"C:\Docs\BaoGia.txt", "BaoGia.txt", ".txt", 120, DateTime.UtcNow.Ticks, "Báo giá triển khai hệ thống Fizibox Luna quý 4"),
                new DocumentIndexEntry(@"C:\Docs\HopDong.docx", "HopDong.docx", ".docx", 240, DateTime.UtcNow.Ticks, "Hợp đồng thuê văn phòng điều khoản phạt chậm thanh toán 5%")
            ]);

            // Diacritic-insensitive search ("hop dong" matches "Hợp đồng")
            IReadOnlyList<DocumentSearchHit> hits = await index.SearchAsync("hop dong thanh toan");
            Assert.Single(hits);
            Assert.Equal("HopDong.docx", hits[0].FileName);
            Assert.Contains("Hợp", hits[0].Snippet, StringComparison.OrdinalIgnoreCase);

            // Empty query ranks by open_count (frecency)
            await index.RecordOpenAsync(@"C:\Docs\BaoGia.txt");
            await index.RecordOpenAsync(@"C:\Docs\BaoGia.txt");
            IReadOnlyList<DocumentSearchHit> recent = await index.SearchAsync(string.Empty);
            Assert.Equal(2, recent.Count);
            Assert.Equal("BaoGia.txt", recent[0].FileName);
            Assert.Equal(2, recent[0].OpenCount);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void DocumentTextExtractor_ExtractsOpenXmlDocxText()
    {
        string tempDocx = Path.Combine(Path.GetTempPath(), $"lim-sample-{Guid.NewGuid():N}.docx");
        try
        {
            using (ZipArchive zip = ZipFile.Open(tempDocx, ZipArchiveMode.Create))
            {
                ZipArchiveEntry entry = zip.CreateEntry("word/document.xml");
                using StreamWriter writer = new(entry.Open(), Encoding.UTF8);
                writer.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>Điều khoản bảo mật Fizibox</w:t></w:r></w:p></w:body></w:document>");
            }

            string text = DocumentTextExtractor.ExtractText(tempDocx, ".docx", new FileInfo(tempDocx).Length);
            Assert.Contains("Điều khoản bảo mật Fizibox", text);
        }
        finally
        {
            if (File.Exists(tempDocx)) File.Delete(tempDocx);
        }
    }

    [Fact]
    public async Task BackgroundWorker_IndexesFolderSkipsExcludedDirsAndPrunesDeletedFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), $"lim-worker-root-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(Path.GetTempPath(), $"lim-worker-idx-{Guid.NewGuid():N}.db");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "node_modules"));

        string keptFile = Path.Combine(root, "KeHoach2026.md");
        string ignoredFile = Path.Combine(root, "node_modules", "secret.txt");
        await File.WriteAllTextAsync(keptFile, "Kế hoạch ra mắt Lim Desktop tại Fizibox");
        await File.WriteAllTextAsync(ignoredFile, "Không được lập chỉ mục thư mục node_modules");

        try
        {
            DocumentSearchIndex index = new(dbPath);
            using DocumentIndexWorker worker = new(index);
            TaskCompletionSource<IndexWorkerProgress> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            worker.ProgressChanged += p =>
            {
                if (!p.IsIndexing && p.ScannedFiles > 0)
                {
                    done.TrySetResult(p);
                }
            };

            worker.EnqueueFullScan([root]);
            IndexWorkerProgress finalProgress = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, finalProgress.TotalInIndex);

            IReadOnlyList<DocumentSearchHit> hits = await index.SearchAsync("KeHoach");
            Assert.Single(hits);
            Assert.Equal(keptFile, hits[0].FullPath);

            // Delete file and re-scan → worker prunes stale index entry
            File.Delete(keptFile);
            TaskCompletionSource<IndexWorkerProgress> pruned = new(TaskCreationOptions.RunContinuationsAsynchronously);
            worker.ProgressChanged += p =>
            {
                if (!p.IsIndexing && p.TotalInIndex == 0)
                {
                    pruned.TrySetResult(p);
                }
            };
            worker.EnqueueFullScan([root]);
            await pruned.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, await index.GetTotalIndexedCountAsync());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public async Task DeleteUnderRootAndWatcherExclusion_WorkCorrectly()
    {
        // Watcher must NOT reject paths simply because the watched root itself sits under AppData
        string watchedRoot = @"C:\Users\demo\AppData\Local\LimDesktop\workspace";
        Assert.False(DocumentIndexWorker.IsPathInExcludedDirectory(watchedRoot, Path.Combine(watchedRoot, "notes.md")));
        Assert.True(DocumentIndexWorker.IsPathInExcludedDirectory(watchedRoot, Path.Combine(watchedRoot, "node_modules", "pkg.js")));

        string dbPath = Path.Combine(Path.GetTempPath(), $"lim-del-root-{Guid.NewGuid():N}.db");
        try
        {
            DocumentSearchIndex index = new(dbPath);
            await index.InitializeAsync();
            await index.UpsertBatchAsync(
            [
                new DocumentIndexEntry(@"C:\FolderA\secret.txt", "secret.txt", ".txt", 50, DateTime.UtcNow.Ticks, "Nội dung thư mục A"),
                new DocumentIndexEntry(@"C:\FolderB\keep.txt", "keep.txt", ".txt", 50, DateTime.UtcNow.Ticks, "Nội dung thư mục B")
            ]);

            await index.DeleteUnderRootAsync(@"C:\FolderA");
            Assert.Empty(await index.SearchAsync("thư mục A"));
            Assert.Single(await index.SearchAsync("thư mục B"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }
}
