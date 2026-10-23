namespace VirtualCompany.Domain.Entities;

/// <summary>Daily wall-clock cadence. Gaps move to the first valid minute; folds use the earlier UTC instant.</summary>
public static class TestCompanyScheduleCadence
{
    public const int MaximumDays = 90;
    public const int MaximumOccurrences = 90;
    public const int MaximumRecordsPerRun = 5;
    public const int MaximumRecordsPerDay = 10;
    public static DateTime ResolveUtc(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) local = local.AddTicks(-(local.Ticks % TimeSpan.TicksPerMinute));
        for (var i = 0; zone.IsInvalidTime(local); i++)
        {
            if (i >= 1440) throw new ArgumentException("Timezone has an unsupported gap.");
            local = local.AddMinutes(1);
        }
        return zone.IsAmbiguousTime(local)
            ? new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime
            : TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
    public static IReadOnlyList<(DateOnly LocalDate, DateTime DueUtc)> Slots(DateOnly first, TimeOnly time,
        int everyDays, DateTime starts, DateTime ends, string timezone)
    {
        if (everyDays is < 1 or > 30 || ends <= starts || ends - starts > TimeSpan.FromDays(MaximumDays))
            throw new ArgumentException("Use a cadence of 1–30 days and a window of at most 90 days.");
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timezone);
        var result = new List<(DateOnly, DateTime)>();
        for (var i = 0; i <= MaximumDays + 1; i += everyDays)
        {
            var date = first.AddDays(i); var due = ResolveUtc(date, time, zone);
            if (due > ends) break;
            if (due >= starts) result.Add((date, due));
        }
        return result;
    }
}
