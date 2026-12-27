using System.Globalization;
using System.Text;

namespace Lim.Desktop.Core.Productivity;

public static class IcsCalendarParser
{
    private const int MaxIcsBytes = 5 * 1024 * 1024;

    public static async Task<IReadOnlyList<CalendarEventItem>> FetchFromUrlAsync(
        string icsUrl,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc,
        HttpClient? httpClient = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(icsUrl) || !Uri.TryCreate(icsUrl.Trim(), UriKind.Absolute, out Uri? uri))
        {
            throw new InvalidOperationException("Địa chỉ lịch .ics không hợp lệ.");
        }

        bool isHttps = uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        bool isLoopbackHttp = uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && uri.IsLoopback;
        if (!isHttps && !isLoopbackHttp)
        {
            throw new InvalidOperationException("Liên kết lịch .ics bắt buộc sử dụng HTTPS.");
        }

        bool owns = httpClient is null;
        HttpClient client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            using HttpResponseMessage resp = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength > MaxIcsBytes)
            {
                throw new InvalidOperationException("Tệp lịch .ics vượt quá giới hạn 5 MB.");
            }

            await using Stream s = await resp.Content.ReadAsStreamAsync(ct);
            using MemoryStream ms = new();
            byte[] buf = new byte[16 * 1024];
            int total = 0;
            int read;
            while ((read = await s.ReadAsync(buf, ct)) > 0)
            {
                total += read;
                if (total > MaxIcsBytes)
                {
                    throw new InvalidOperationException("Tệp lịch .ics vượt quá giới hạn 5 MB.");
                }
                ms.Write(buf, 0, read);
            }

            string text = Encoding.UTF8.GetString(ms.ToArray());
            return Parse(text, uri.Host, windowStartUtc, windowEndUtc);
        }
        finally
        {
            if (owns)
            {
                client.Dispose();
            }
        }
    }

    public static IReadOnlyList<CalendarEventItem> Parse(
        string icsContent,
        string sourceName,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        if (string.IsNullOrWhiteSpace(icsContent))
        {
            return [];
        }

        List<string> lines = UnfoldLines(icsContent);
        List<CalendarEventItem> results = [];

        bool inEvent = false;
        string uid = string.Empty;
        string summary = string.Empty;
        string location = string.Empty;
        string? dtStartRaw = null;
        string? dtStartParams = null;
        string? dtEndRaw = null;
        string? dtEndParams = null;
        string? rrule = null;

        foreach (string line in lines)
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                inEvent = true;
                uid = Guid.NewGuid().ToString("N");
                summary = string.Empty;
                location = string.Empty;
                dtStartRaw = null;
                dtStartParams = null;
                dtEndRaw = null;
                dtEndParams = null;
                rrule = null;
                continue;
            }

            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (inEvent && !string.IsNullOrWhiteSpace(dtStartRaw) && !string.IsNullOrWhiteSpace(summary))
                {
                    if (TryParseIcsDateTime(dtStartRaw, dtStartParams, out DateTimeOffset startUtc, out bool isAllDay))
                    {
                        DateTimeOffset endUtc = !string.IsNullOrWhiteSpace(dtEndRaw) &&
                                                TryParseIcsDateTime(dtEndRaw, dtEndParams, out DateTimeOffset parsedEnd, out _)
                            ? parsedEnd
                            : isAllDay ? startUtc.AddDays(1) : startUtc.AddHours(1);

                        if (endUtc < startUtc)
                        {
                            endUtc = startUtc.AddMinutes(30);
                        }

                        IEnumerable<DateTimeOffset> occurrences = string.IsNullOrWhiteSpace(rrule)
                            ? [startUtc]
                            : ExpandRecurrence(startUtc, rrule, windowStartUtc, windowEndUtc);

                        TimeSpan duration = endUtc - startUtc;
                        foreach (DateTimeOffset occStart in occurrences)
                        {
                            DateTimeOffset occEnd = occStart + duration;
                            if (occEnd >= windowStartUtc && occStart <= windowEndUtc)
                            {
                                string eventId = $"{sourceName}:{uid}:{occStart:yyyyMMddTHHmmssZ}";
                                results.Add(new CalendarEventItem(
                                    Id: eventId,
                                    SourceName: sourceName,
                                    Uid: uid,
                                    Summary: UnescapeIcsText(summary),
                                    Location: UnescapeIcsText(location),
                                    StartUtc: occStart,
                                    EndUtc: occEnd,
                                    IsAllDay: isAllDay,
                                    RemindedAtUtc: null));
                            }
                        }
                    }
                }

                inEvent = false;
                continue;
            }

            if (!inEvent)
            {
                continue;
            }

            int colonIdx = line.IndexOf(':');
            if (colonIdx <= 0)
            {
                continue;
            }

            string propPart = line[..colonIdx];
            string valuePart = line[(colonIdx + 1)..];
            int semiIdx = propPart.IndexOf(';');
            string propName = (semiIdx > 0 ? propPart[..semiIdx] : propPart).Trim().ToUpperInvariant();
            string propParams = semiIdx > 0 ? propPart[(semiIdx + 1)..] : string.Empty;

            switch (propName)
            {
                case "UID":
                    uid = valuePart.Trim();
                    break;
                case "SUMMARY":
                    summary = valuePart.Trim();
                    break;
                case "LOCATION":
                    location = valuePart.Trim();
                    break;
                case "DTSTART":
                    dtStartRaw = valuePart.Trim();
                    dtStartParams = propParams;
                    break;
                case "DTEND":
                    dtEndRaw = valuePart.Trim();
                    dtEndParams = propParams;
                    break;
                case "RRULE":
                    rrule = valuePart.Trim();
                    break;
            }
        }

        return results.OrderBy(e => e.StartUtc).ToList();
    }

    private static List<string> UnfoldLines(string raw)
    {
        string[] rawLines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        List<string> unfolded = new(rawLines.Length);
        foreach (string line in rawLines)
        {
            if ((line.StartsWith(' ') || line.StartsWith('\t')) && unfolded.Count > 0)
            {
                unfolded[^1] += line[1..];
            }
            else if (!string.IsNullOrEmpty(line))
            {
                unfolded.Add(line);
            }
        }
        return unfolded;
    }

    private static bool TryParseIcsDateTime(string value, string? parameters, out DateTimeOffset utc, out bool isAllDay)
    {
        utc = default;
        isAllDay = false;
        string v = value.Trim();

        if (v.Length == 8 && DateTime.TryParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dateOnly))
        {
            isAllDay = true;
            utc = new DateTimeOffset(DateTime.SpecifyKind(dateOnly, DateTimeKind.Local)).ToUniversalTime();
            return true;
        }

        if (v.EndsWith('Z') && DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime dtUtc))
        {
            utc = new DateTimeOffset(dtUtc, TimeSpan.Zero);
            return true;
        }

        if (DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dtLocal))
        {
            TimeZoneInfo tz = ResolveTimeZone(parameters);
            TimeSpan offset = tz.GetUtcOffset(dtLocal);
            utc = new DateTimeOffset(dtLocal, offset).ToUniversalTime();
            return true;
        }

        return false;
    }

    private static TimeZoneInfo ResolveTimeZone(string? parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters))
        {
            return TimeZoneInfo.Local;
        }

        foreach (string part in parameters.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("TZID=", StringComparison.OrdinalIgnoreCase))
            {
                string tzid = part["TZID=".Length..].Trim().Trim('"');
                if (TimeZoneInfo.TryFindSystemTimeZoneById(tzid, out TimeZoneInfo? found))
                {
                    return found;
                }
            }
        }

        return TimeZoneInfo.Local;
    }

    private static IEnumerable<DateTimeOffset> ExpandRecurrence(
        DateTimeOffset startUtc,
        string rrule,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        Dictionary<string, string> parts = new(StringComparer.OrdinalIgnoreCase);
        foreach (string kv in rrule.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = kv.IndexOf('=');
            if (eq > 0)
            {
                parts[kv[..eq].Trim()] = kv[(eq + 1)..].Trim();
            }
        }

        if (!parts.TryGetValue("FREQ", out string? freq))
        {
            yield return startUtc;
            yield break;
        }

        int interval = parts.TryGetValue("INTERVAL", out string? intRaw) && int.TryParse(intRaw, out int iv) && iv > 0 ? iv : 1;
        int maxCount = parts.TryGetValue("COUNT", out string? cntRaw) && int.TryParse(cntRaw, out int cnt) && cnt > 0 ? cnt : 200;
        DateTimeOffset untilUtc = windowEndUtc;
        if (parts.TryGetValue("UNTIL", out string? untilRaw) && TryParseIcsDateTime(untilRaw, null, out DateTimeOffset parsedUntil, out _))
        {
            if (parsedUntil < untilUtc)
            {
                untilUtc = parsedUntil;
            }
        }

        HashSet<DayOfWeek>? byDay = null;
        if (parts.TryGetValue("BYDAY", out string? byDayRaw))
        {
            byDay = [];
            foreach (string token in byDayRaw.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string code = token.Length >= 2 ? token[^2..].ToUpperInvariant() : string.Empty;
                DayOfWeek? dow = code switch
                {
                    "MO" => DayOfWeek.Monday,
                    "TU" => DayOfWeek.Tuesday,
                    "WE" => DayOfWeek.Wednesday,
                    "TH" => DayOfWeek.Thursday,
                    "FR" => DayOfWeek.Friday,
                    "SA" => DayOfWeek.Saturday,
                    "SU" => DayOfWeek.Sunday,
                    _ => null
                };
                if (dow.HasValue)
                {
                    byDay.Add(dow.Value);
                }
            }
        }

        DateTimeOffset cursor = startUtc;
        int emitted = 0;
        int safety = 0;
        while (cursor <= untilUtc && emitted < maxCount && safety++ < 2000)
        {
            if (freq.Equals("WEEKLY", StringComparison.OrdinalIgnoreCase) && byDay is { Count: > 0 })
            {
                DateTimeOffset weekStart = cursor.AddDays(-(int)cursor.DayOfWeek);
                for (int d = 0; d < 7; d++)
                {
                    DateTimeOffset candidate = weekStart.AddDays(d);
                    if (candidate < startUtc || candidate > untilUtc)
                    {
                        continue;
                    }
                    if (byDay.Contains(candidate.DayOfWeek))
                    {
                        emitted++;
                        if (candidate >= windowStartUtc.AddDays(-1) && candidate <= windowEndUtc)
                        {
                            yield return candidate;
                        }
                        if (emitted >= maxCount)
                        {
                            yield break;
                        }
                    }
                }
                cursor = cursor.AddDays(7 * interval);
                continue;
            }

            emitted++;
            if (cursor >= windowStartUtc.AddDays(-1) && cursor <= windowEndUtc)
            {
                yield return cursor;
            }

            cursor = freq.ToUpperInvariant() switch
            {
                "DAILY" => cursor.AddDays(interval),
                "WEEKLY" => cursor.AddDays(7 * interval),
                "MONTHLY" => cursor.AddMonths(interval),
                "YEARLY" => cursor.AddYears(interval),
                _ => untilUtc.AddDays(1)
            };
        }
    }

    private static string UnescapeIcsText(string text) =>
        text.Replace(@"\n", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace(@"\,", ",", StringComparison.Ordinal)
            .Replace(@"\;", ";", StringComparison.Ordinal)
            .Replace(@"\\", @"\", StringComparison.Ordinal);
}
