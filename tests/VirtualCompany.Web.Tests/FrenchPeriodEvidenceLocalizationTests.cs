using System.Globalization;
using VirtualCompany.Web.Localization.Shared;
using VirtualCompany.Web.Services;
using Xunit;

namespace VirtualCompany.Web.Tests;

public sealed class FrenchPeriodEvidenceLocalizationTests
{
    [Fact]
    public void French_evidence_translates_the_period_and_amount_labels_but_retains_notes()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            var week = new WeeklyWorkspacePeriodViewModel(
                new DateOnly(2026, 9, 7), new DateOnly(2026, 9, 13), "UTC", DayOfWeek.Monday,
                default, default, default, default, default, false, "original week", "original comparison");
            var metric = new WeeklyWorkspaceMetricViewModel(
                "finance.cash.EUR", "Cash at weekly cutoff · EUR", 100, "100", null, "", "balance", "", "", []);

            Assert.Equal("Clôture comptable", PeriodEvidenceResources.Text("Accounting close"));
            Assert.Equal("Indisponible", PeriodEvidenceResources.Text("Unavailable"));
            Assert.Equal("indisponible", PeriodEvidenceResources.Text("unavailable"));
            Assert.Equal("Trésorerie à la date d’arrêté hebdomadaire · EUR", PeriodEvidenceResources.MetricLabel(metric));
            var finance = new MonthlyWorkspaceSectionViewModel("finance", "", "", "current", default, [], [], "", "");
            Assert.Equal("2,5 jours", PeriodEvidenceResources.FactValue(finance, new("Runway", "2.5 days")));
            Assert.Equal("Du 7 sept. au 13 sept. 2026", PeriodEvidenceResources.WeekLabel(week));
            Assert.EndsWith("(semaine terminée)", PeriodEvidenceResources.ComparisonWeek(week));
            Assert.Equal("Sources à jour : 2 sur 3", PeriodEvidenceResources.Summary("2 of 3 sources current", true));
            Assert.Equal("2 of 3 sources current", PeriodEvidenceResources.Summary("2 of 3 sources current", false));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
