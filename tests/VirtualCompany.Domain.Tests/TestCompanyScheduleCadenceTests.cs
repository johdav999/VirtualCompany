using VirtualCompany.Domain.Entities;
using Xunit;

namespace VirtualCompany.Domain.Tests;

public sealed class TestCompanyScheduleCadenceTests
{
    [Fact]
    public void Stockholm_gap_moves_to_first_valid_minute_and_fold_uses_earlier_utc_once()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Stockholm");
        Assert.Equal(new DateTime(2026, 3, 29, 1, 0, 0, DateTimeKind.Utc), TestCompanyScheduleCadence.ResolveUtc(new(2026, 3, 29), new(2, 30), zone));
        Assert.Equal(new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc), TestCompanyScheduleCadence.ResolveUtc(new(2026, 10, 25), new(2, 30), zone));
        var slots = TestCompanyScheduleCadence.Slots(new(2026, 10, 24), new(2, 30), 1,
            new(2026, 10, 24, 0, 0, 0, DateTimeKind.Utc), new(2026, 10, 27, 0, 0, 0, DateTimeKind.Utc), zone.Id);
        Assert.Equal(3, slots.Count); Assert.Equal(3, slots.Select(x => x.DueUtc).Distinct().Count());
        Assert.Equal(TimeSpan.FromHours(25), slots[2].DueUtc - slots[1].DueUtc);
    }
    [Theory]
    [InlineData(0, 5)] [InlineData(31, 5)] [InlineData(1, 91)] [InlineData(1, 0)]
    public void Unbounded_or_invalid_cadences_are_refused(int cadence, int days)
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Throws<ArgumentException>(() => TestCompanyScheduleCadence.Slots(new(2026, 1, 1), new(12, 0), cadence, start, start.AddDays(days), "UTC"));
    }
}
