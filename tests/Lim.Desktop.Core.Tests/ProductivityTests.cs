using System.Text.Json;
using Lim.Desktop.Core.Productivity;
using Lim.Desktop.Core.Storage;
using Lim.Desktop.Tools.Execution;
using Lim.Desktop.Tools.Policy;
using Lim.Desktop.Tools.Sandbox;
using Lim.Desktop.Tools.Security;
using Xunit;

namespace Lim.Desktop.Core.Tests;

public sealed class ProductivityTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "lim-prod-tests-" + Guid.NewGuid().ToString("N"));

    public ProductivityTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task SqliteProductivityStore_CrudRemindersSnoozeAndCalendarEventsWork()
    {
        SqliteProductivityStore store = new(Path.Combine(_tempRoot, "prod.db"));
        await store.InitializeAsync();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        TodoTaskItem t1 = await store.AddTaskAsync("Gửi báo cáo tuần", "Cho đối tác", now.AddMinutes(-2), now.AddMinutes(-2));
        TodoTaskItem t2 = await store.AddTaskAsync("Kiểm tra hợp đồng", "", now.AddHours(3), now.AddHours(3));

        IReadOnlyList<TodoTaskItem> all = await store.ListTasksAsync();
        Assert.Equal(2, all.Count);

        IReadOnlyList<TodoTaskItem> due = await store.ClaimDueTaskRemindersAsync(now);
        Assert.Single(due);
        Assert.Equal(t1.Id, due[0].Id);

        // Claiming again returns empty (no duplicate reminder)
        Assert.Empty(await store.ClaimDueTaskRemindersAsync(now));

        // Snooze resets reminder into future
        Assert.True(await store.SnoozeTaskAsync(t1.Id, TimeSpan.FromMinutes(10)));
        Assert.Empty(await store.ClaimDueTaskRemindersAsync(now));

        // Complete by keyword
        Assert.True(await store.SetTaskCompletedAsync("hợp đồng", true));
        IReadOnlyList<TodoTaskItem> openOnly = await store.ListTasksAsync(includeCompleted: false);
        Assert.Single(openOnly);
        Assert.Equal(t1.Id, openOnly[0].Id);

        // Calendar events + upcoming reminder
        CalendarEventItem ev = new(
            "src:u1:20261227T050000Z",
            "src",
            "u1",
            "Họp chốt kế hoạch",
            "Microsoft Teams",
            now.AddMinutes(3),
            now.AddMinutes(33),
            IsAllDay: false,
            RemindedAtUtc: null);
        await store.ReplaceCalendarSourceEventsAsync("src", [ev]);

        IReadOnlyList<CalendarEventItem> upcoming = await store.ClaimUpcomingEventRemindersAsync(now, minutesBefore: 5);
        Assert.Single(upcoming);
        Assert.Equal("Họp chốt kế hoạch", upcoming[0].Summary);
        Assert.Empty(await store.ClaimUpcomingEventRemindersAsync(now, minutesBefore: 5));
    }

    [Fact]
    public async Task IcsCalendarParser_ParsesUtcTimezoneAllDayAndWeeklyRecurrence_AndRejectsHttp()
    {
        string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VEVENT
            UID:evt-1
            DTSTART:20261227T080000Z
            DTEND:20261227T090000Z
            SUMMARY:Họp giao ban\, tuần mới
            LOCATION:Microsoft Teams
            RRULE:FREQ=DAILY;COUNT=3
            END:VEVENT
            BEGIN:VEVENT
            UID:evt-2
            DTSTART;VALUE=DATE:20261228
            SUMMARY:Nghỉ lễ
            END:VEVENT
            END:VCALENDAR
            """;

        DateTimeOffset winStart = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset winEnd = new(2026, 12, 31, 23, 59, 0, TimeSpan.Zero);
        IReadOnlyList<CalendarEventItem> events = IcsCalendarParser.Parse(ics, "test", winStart, winEnd);

        Assert.Equal(4, events.Count); // 3 daily occurrences + 1 all-day event
        Assert.Contains(events, e => e.Summary == "Họp giao ban, tuần mới" && e.Location == "Microsoft Teams");
        Assert.Contains(events, e => e.Summary == "Nghỉ lễ" && e.IsAllDay);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            IcsCalendarParser.FetchFromUrlAsync("http://calendar.example.com/basic.ics", winStart, winEnd));
    }

    [Fact]
    public async Task LocalToolExecutor_ExecutesTodoAndCalendarTools()
    {
        SqliteProductivityStore store = new(Path.Combine(_tempRoot, "tools-prod.db"));
        await store.InitializeAsync();

        PathSandbox sandbox = new(Path.Combine(_tempRoot, "ws"));
        ToolPolicyEngine policy = new(new EmptyPolicyReader());
        ActiveToolRegistry active = new();
        LocalToolExecutor executor = new(
            sandbox,
            policy,
            active,
            new StubConsent(),
            new StubAudit(),
            productivityStore: store);

        ToolExecutionContext ctx = new(new Dictionary<string, bool>());

        using JsonDocument addDoc = JsonDocument.Parse("""{"title":"Gửi báo giá khách hàng","inMinutes":30}""");
        ToolExecutionResult addRes = await executor.ExecuteAsync("todo.add", addDoc.RootElement, ctx);
        Assert.True(addRes.Succeeded);
        Assert.Contains("Gửi báo giá", addRes.Output);

        using JsonDocument listDoc = JsonDocument.Parse("""{}""");
        ToolExecutionResult listRes = await executor.ExecuteAsync("todo.list", listDoc.RootElement, ctx);
        Assert.True(listRes.Succeeded);
        Assert.Contains("Gửi báo giá khách hàng", listRes.Output);

        using JsonDocument doneDoc = JsonDocument.Parse("""{"keyword":"báo giá"}""");
        ToolExecutionResult doneRes = await executor.ExecuteAsync("todo.complete", doneDoc.RootElement, ctx);
        Assert.True(doneRes.Succeeded);

        using JsonDocument calDoc = JsonDocument.Parse("""{"days":3}""");
        ToolExecutionResult calRes = await executor.ExecuteAsync("calendar.today", calDoc.RootElement, ctx);
        Assert.True(calRes.Succeeded);
    }

    private sealed class EmptyPolicyReader : IEnterprisePolicyReader
    {
        public EnterpriseToolPolicy Read() => new();
    }

    private sealed class StubConsent : IUserConsentVerifier
    {
        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ConsentVerificationResult> VerifyAsync(nint ownerHwnd, string promptMessage, CancellationToken ct = default) =>
            Task.FromResult(new ConsentVerificationResult(true));
    }

    private sealed class StubAudit : ILocalAuditLogger
    {
        public void Record(string category, string action, string outcome, string? detail = null) { }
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
