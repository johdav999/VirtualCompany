using TimeZoneConverter;
using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Infrastructure.Operations.Reporting;

public static class ReportScheduleCalendar
{
    public static TimeZoneInfo Zone(string id)
    {
        try { return TZConvert.GetTimeZoneInfo(id); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        { throw new ArgumentException("Choose a valid company timezone."); }
    }

    public static DateTime Next(ReportScheduleRequest definition, DateTime afterUtc)
    {
        var zone = Zone(definition.TimeZoneId);
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(afterUtc, DateTimeKind.Utc), zone);
        var month = new DateOnly(local.Year, local.Month, 1);
        var holidays = (definition.Holidays ?? []).ToHashSet();
        if (definition.Frequency == "daily")
        {
            for (var offset = 0; offset < 740; offset++)
            {
                var day = DateOnly.FromDateTime(local).AddDays(offset);
                if (definition.BusinessDays && (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || holidays.Contains(day))) continue;
                var utc = ResolveUtc(day, definition, zone);
                if (utc > afterUtc) return utc;
            }
            throw new ArgumentException("The calendar has no eligible daily report occurrence in the next two years.");
        }
        for (var offset = 0; offset < 25; offset++)
        {
            var selected = month.AddMonths(offset);
            DateOnly? day = null;
            if (!definition.BusinessDays) day = selected.AddDays(definition.DayOfMonth - 1);
            else
            {
                var count = 0;
                for (var date = selected; date.Month == selected.Month; date = date.AddDays(1))
                {
                    if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || holidays.Contains(date)) continue;
                    if (++count == definition.DayOfMonth) { day = date; break; }
                }
            }
            if (day == null) continue;
            var utc = ResolveUtc(day.Value, definition, zone);
            if (utc > afterUtc) return utc;
        }
        throw new ArgumentException("The calendar has no eligible report occurrence in the next two years.");
    }

    private static DateTime ResolveUtc(DateOnly day, ReportScheduleRequest definition, TimeZoneInfo zone)
    {
        var time = day.ToDateTime(new TimeOnly(definition.Hour, definition.Minute));
        // A missing wall-clock minute advances to the first valid minute. An overlap selects its first occurrence.
        for (var minute = 0; zone.IsInvalidTime(time) && minute < 180; minute++) time = time.AddMinutes(1);
        if (zone.IsInvalidTime(time)) throw new ArgumentException("This calendar cannot resolve the scheduled local time.");
        return zone.IsAmbiguousTime(time)
            ? new DateTimeOffset(time, zone.GetAmbiguousTimeOffsets(time).Max()).UtcDateTime
            : TimeZoneInfo.ConvertTimeToUtc(time, zone);
    }

    public static (DateTime Occurrence, DateTime Next) LatestDue(ReportScheduleRequest definition, DateTime firstDue, DateTime now)
    {
        var occurrence = firstDue;
        var next = Next(definition, occurrence);
        // Schedules coalesce missed occurrences into the latest due occurrence.
        for (var count = 0; next <= now && count < 1200; count++)
        { occurrence = next; next = Next(definition, occurrence); }
        if (next <= now) throw new ArgumentException("This schedule is too old to resume automatically. Save it again.");
        return (occurrence, next);
    }
}
