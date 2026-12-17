using System.Globalization;
using System.Data;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Documents;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared;

namespace VirtualCompany.Infrastructure.Finance;


public sealed partial class CompanyFinanceReadService
{
    public async Task<IReadOnlyList<FinanceAccountBalanceDto>> GetBalancesAsync(
        GetFinanceBalancesQuery query,
        CancellationToken cancellationToken)
    {
        EnsureTenant(query.CompanyId);
        await EnsureFinanceInitializedAsync(query.CompanyId, cancellationToken);
        var asOfUtc = NormalizeUtc(query.AsOfUtc) ?? DateTime.UtcNow;
        return await BuildAccountBalancesAsync(query.CompanyId, asOfUtc, cancellationToken);
    }

    public async Task<FinanceAgentQueryResultDto> ResolveAgentQueryAsync(
        GetFinanceAgentQueryQuery query,
        CancellationToken cancellationToken)
    {
        EnsureTenant(query.CompanyId);
        var sourceFilter = FinanceDataSources.NormalizeOperationalRead(query.SourceFilter);
        await EnsureFinanceInitializedAsync(query.CompanyId, cancellationToken, sourceFilter);

        if (!FinanceAgentQueryRouting.TryResolveIntent(query.QueryText, out var intent))
        {
            throw new ArgumentException(
                $"Unsupported finance agent query '{query.QueryText}'. Supported queries: {string.Join(", ", FinanceAgentQueryRouting.SupportedPhrases)}.",
                nameof(query));
        }

        if (intent == FinanceAgentQueryIntents.GetInvoiceStatus)
        {
            return await ResolveInvoiceStatusAsync(query, sourceFilter, cancellationToken);
        }

        var asOfUtc = NormalizeUtc(query.AsOfUtc) ?? DateTime.UtcNow;
        var timeZone = await ResolveCompanyTimeZoneAsync(query.CompanyId, cancellationToken);

        return intent switch
        {
            FinanceAgentQueryIntents.OverdueSupplierBills =>
                await ResolveOverdueSupplierBillsAsync(query.CompanyId, query.QueryText, asOfUtc, sourceFilter, cancellationToken),
            FinanceAgentQueryIntents.OpenSupplierBills =>
                await ResolveOpenSupplierBillsAsync(query.CompanyId, query.QueryText, asOfUtc, timeZone, sourceFilter, cancellationToken),
            FinanceAgentQueryIntents.WhatShouldIPayThisWeek =>
                await ResolveSupplierPayablesAsync(query.CompanyId, query.QueryText, asOfUtc, timeZone, sourceFilter, cancellationToken),
            var value when string.Equals(value, FinanceAgentQueryIntents.WhichCustomersAreOverdue, StringComparison.Ordinal) =>
                await ResolveWhichCustomersAreOverdueAsync(query.CompanyId, query.QueryText, asOfUtc, sourceFilter, cancellationToken),
            _ => await ResolveWhyIsCashDownThisMonthAsync(query.CompanyId, query.QueryText, asOfUtc, timeZone, sourceFilter, cancellationToken)
        };
    }

    private async Task<FinanceAgentQueryResultDto> ResolveOverdueSupplierBillsAsync(
        Guid companyId, string queryText, DateTime asOfUtc, string sourceFilter, CancellationToken cancellationToken)
    {
        var date = DateOnly.FromDateTime(asOfUtc);
        var dayStart = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var bills = await FinanceOperationalReportService.OpenSupplierBills(_dbContext, companyId, sourceFilter, dayStart.AddDays(1))
            .Where(x => x.DueUtc < dayStart && x.Amount > x.PaidAmount &&
                (x.PostingStatus == FinanceDocumentPostingStatuses.Booked || x.PostingStatus == FinanceDocumentPostingStatuses.Draft))
            .OrderBy(x => x.DueUtc).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.CounterpartyId, x.Counterparty.Name, x.BillNumber, x.DueUtc, x.Amount, x.PaidAmount, x.Currency, x.PostingStatus })
            .ToListAsync(cancellationToken);

        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        var outstanding = bills.Where(x => FinanceOperationalReportService.RemainingBalance(x.Amount, x.PaidAmount) > 0);
        var booked = outstanding.Where(x => x.PostingStatus == FinanceDocumentPostingStatuses.Booked).ToArray();
        var draftIds = outstanding.Where(x => x.PostingStatus == FinanceDocumentPostingStatuses.Draft).Select(x => x.Id).ToArray();
        var bookedIds = booked.Select(x => x.Id).ToArray();
        var items = booked.Select((x, index) =>
        {
            var remaining = FinanceOperationalReportService.RemainingBalance(x.Amount, x.PaidAmount);
            return new FinanceAgentQueryItemDto(x.Id, "bill", x.CounterpartyId, x.Name, x.BillNumber, x.DueUtc, remaining, x.Currency,
                swedish ? "Bokförd och förfallen." : "Booked and overdue.", index + 1,
                date.DayNumber - DateOnly.FromDateTime(x.DueUtc).DayNumber, null, [x.Id],
                [new("remaining_balance", swedish ? "Återstående saldo" : "Remaining balance", remaining, null, remaining, x.Currency, [x.Id])]);
        }).ToArray();

        var summary = swedish
            ? $"Bokförda förfallna leverantörsfakturor: {booked.Length}. Ej bokförda leverantörsfakturor med passerat förfallodatum: {draftIds.Length}."
            : $"Booked overdue supplier bills: {booked.Length}. Unbooked supplier bills past their due date: {draftIds.Length}.";
        return new(companyId, FinanceAgentQueryIntents.OverdueSupplierBills, FinanceAgentQueryRouting.NormalizeQueryText(queryText),
            summary, items.Length == 0 ? string.Empty : ResolveCurrency(items.Select(x => new FinanceAmountRow(x.Amount, x.Currency))),
            asOfUtc, new(asOfUtc, null, asOfUtc, null, null, "UTC"), items,
            [
                new("overdue_payables_count", swedish ? "Bokförda förfallna leverantörsfakturor" : "Booked overdue supplier bills",
                    booked.Length, null, booked.Length, string.Empty, bookedIds),
                new("unbooked_past_due_supplier_bills_count", swedish ? "Ej bokförda leverantörsfakturor med passerat förfallodatum" : "Unbooked supplier bills past their due date",
                    draftIds.Length, null, draftIds.Length, string.Empty, draftIds)
            ],
            [.. bookedIds, .. draftIds], sourceFilter);
    }

    private async Task<FinanceAgentQueryResultDto> ResolveOpenSupplierBillsAsync(
        Guid companyId, string queryText, DateTime asOfUtc, TimeZoneInfo timeZone, string sourceFilter,
        CancellationToken cancellationToken)
    {
        const int displayLimit = 25;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(asOfUtc, timeZone));
        var rows = await FinanceOperationalReportService.OpenSupplierBills(_dbContext, companyId, sourceFilter, asOfUtc)
            .Where(bill => bill.PaidAmount < bill.Amount &&
                (bill.PostingStatus == FinanceDocumentPostingStatuses.Draft || bill.PostingStatus == FinanceDocumentPostingStatuses.Booked))
            .OrderBy(bill => bill.DueUtc).ThenBy(bill => bill.Id)
            .Select(bill => new
            {
                bill.Id, bill.CounterpartyId, bill.Counterparty.Name, bill.BillNumber, bill.DueUtc,
                bill.Amount, bill.PaidAmount, bill.Currency, bill.PostingStatus, bill.Status
            })
            .Take(displayLimit + 1)
            .ToListAsync(cancellationToken);

        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        var items = rows.Take(displayLimit).Select((bill, index) =>
        {
            var remaining = FinanceOperationalReportService.RemainingBalance(bill.Amount, bill.PaidAmount);
            var daysOverdue = today.DayNumber - DateOnly.FromDateTime(bill.DueUtc).DayNumber;
            var posting = bill.PostingStatus == FinanceDocumentPostingStatuses.Draft
                ? (swedish ? "Ej bokförd" : "Unposted")
                : (swedish ? "Bokförd" : "Booked");
            var review = bill.Status switch
            {
                "approved" => swedish ? "Godkänd" : "Approved",
                "pending_approval" => swedish ? "Väntar på godkännande" : "Awaiting approval",
                _ => null
            };
            var reason = review is null ? posting : $"{review} · {posting}";
            return new FinanceAgentQueryItemDto(bill.Id, "bill", bill.CounterpartyId, bill.Name, bill.BillNumber,
                bill.DueUtc, remaining, bill.Currency, reason, index + 1, daysOverdue > 0 ? daysOverdue : null,
                null, [bill.Id],
                [new("remaining_balance", swedish ? "Återstående saldo" : "Remaining balance",
                    remaining, null, remaining, bill.Currency, [bill.Id])]);
        }).ToArray();

        var summary = rows.Count > displayLimit
            ? (swedish
                ? $"Visar de {displayLimit} leverantörsfakturorna med tidigast förfallodatum som har ett återstående saldo. Fler finns under Leverantörsfakturor."
                : $"Showing the {displayLimit} supplier bills with the earliest due dates and an outstanding balance. More are available in Supplier bills.")
            : (swedish
                ? $"Leverantörsfakturor med ett återstående saldo: {items.Length}."
                : $"Supplier bills with an outstanding balance: {items.Length}.");
        return new(companyId, FinanceAgentQueryIntents.OpenSupplierBills, FinanceAgentQueryRouting.NormalizeQueryText(queryText),
            summary, items.Length == 0 ? string.Empty : ResolveCurrency(items.Select(item => new FinanceAmountRow(item.Amount, item.Currency))),
            asOfUtc, new(asOfUtc, null, asOfUtc, null, null, timeZone.Id), items, [],
            items.SelectMany(item => item.SourceRecordIds).ToArray(), sourceFilter);
    }

    private async Task<FinanceAgentQueryResultDto> ResolveSupplierPayablesAsync(
        Guid companyId,
        string queryText,
        DateTime asOfUtc,
        TimeZoneInfo timeZone,
        string sourceFilter,
        CancellationToken cancellationToken)
    {
        var weekWindow = ResolveCurrentWeekWindow(asOfUtc, timeZone);
        var completedAllocations = await LoadBillAllocationSummariesAsync(
            companyId,
            PaymentStatuses.Completed,
            PaymentTypes.Outgoing,
            null,
            asOfUtc.AddTicks(1),
            sourceFilter, cancellationToken);
        var scheduledAllocations = await LoadBillAllocationSummariesAsync(
            companyId,
            PaymentStatuses.Pending,
            PaymentTypes.Outgoing,
            weekWindow.WindowStartUtc,
            weekWindow.WindowEndUtc,
            sourceFilter, cancellationToken);

        var rows = await ApplySourceFilter(_dbContext.FinanceBills
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.DueUtc < weekWindow.WindowEndUtc), companyId, sourceFilter, "supplier_invoice", "bill")
            .Select(x => new AgentBillQueryRow(
                x.Id,
                x.CounterpartyId,
                x.Counterparty.Name,
                x.BillNumber,
                x.DueUtc,
                x.Amount,
                x.Currency,
                x.Status,
                x.SettlementStatus))
            .ToListAsync(cancellationToken);

        var localAsOfDate = TimeZoneInfo.ConvertTimeFromUtc(asOfUtc, timeZone).Date;
        var items = rows
            .Where(x => IsIncludedPayable(x.Status, x.SettlementStatus))
            .Select(row =>
            {
                var completed = completedAllocations.TryGetValue(row.Id, out var completedValue)
                    ? completedValue
                    : AllocationSummary.Empty;
                var scheduled = scheduledAllocations.TryGetValue(row.Id, out var scheduledValue)
                    ? scheduledValue
                    : AllocationSummary.Empty;
                var remaining = CalculateRemainingBalance(row.Amount, completed.Amount);
                if (remaining <= 0m)
                {
                    return null;
                }

                var localDueDate = TimeZoneInfo.ConvertTimeFromUtc(row.DueUtc, timeZone).Date;
                var daysOverdue = row.DueUtc < asOfUtc
                    ? Math.Max(0, (localAsOfDate - localDueDate).Days)
                    : (int?)null;
                var sourceRecordIds = DistinctIds([row.Id, .. completed.SourceRecordIds, .. scheduled.SourceRecordIds]);
                List<FinanceAgentMetricComponentDto> components =
                [
                    new("original_amount", "Original amount", row.Amount, null, row.Amount, row.Currency, [row.Id]),
                    new("completed_outgoing_allocations", "Completed outgoing allocations", completed.Amount, null, completed.Amount, row.Currency, completed.SourceRecordIds),
                    new("remaining_balance", "Remaining balance", remaining, null, remaining, row.Currency, [row.Id, .. completed.SourceRecordIds]),
                    new("scheduled_outgoing_this_week", "Scheduled outgoing this week", scheduled.Amount, null, scheduled.Amount, row.Currency, scheduled.SourceRecordIds)
                ];

                return new FinanceAgentQueryItemDto(
                    row.Id,
                    "bill",
                    row.CounterpartyId,
                    row.CounterpartyName,
                    row.BillNumber,
                    row.DueUtc,
                    remaining,
                    row.Currency,
                    daysOverdue.HasValue
                        ? $"Overdue by {daysOverdue.Value} day(s)."
                        : "Due within the current company week.",
                    0,
                    daysOverdue,
                    null,
                    sourceRecordIds,
                    components);
            })
            .Where(x => x is not null)
            .OrderBy(x => x!.DaysOverdue.HasValue ? 0 : 1)
            .ThenBy(x => x!.DueUtc)
            .ThenByDescending(x => x!.Amount)
            .ThenBy(x => x!.RecordId)
            .Select((item, index) => item! with { SortOrder = index + 1 })
            .ToArray();

        var currency = ResolveCurrency(items.Select(x => new FinanceAmountRow(x.Amount, x.Currency)));
        var sourceRecordIds = DistinctIds(items.SelectMany(x => x.SourceRecordIds));

        var totalAmount = items.Sum(x => x.Amount);
        var overdueCount = items.Count(x => x.DaysOverdue.HasValue);

        return new FinanceAgentQueryResultDto(
            companyId,
            FinanceAgentQueryIntents.WhatShouldIPayThisWeek,
            FinanceAgentQueryRouting.NormalizeQueryText(queryText),
            $"Selected {items.Length} payable item(s) totaling {totalAmount:0.00} {currency} for the current company week; {overdueCount} item(s) are already overdue.",
            currency,
            asOfUtc,
            new FinanceAgentQueryPeriodDto(
                asOfUtc,
                weekWindow.WindowStartUtc,
                weekWindow.WindowEndUtc,
                null,
                null,
                timeZone.Id),
            items,
            [
                new FinanceAgentMetricComponentDto("recommended_payables_total", "Recommended payables total", totalAmount, null, totalAmount, currency, sourceRecordIds),
                new FinanceAgentMetricComponentDto("recommended_payables_count", "Recommended payables count", items.Length, null, items.Length, currency, sourceRecordIds),
                new FinanceAgentMetricComponentDto("overdue_payables_count", "Overdue payables count", overdueCount, null, overdueCount, currency, DistinctIds(items.Where(x => x.DaysOverdue.HasValue).SelectMany(x => x.SourceRecordIds)))
            ],
            sourceRecordIds,
            sourceFilter);
    }

    private async Task<FinanceAgentQueryResultDto> ResolveWhichCustomersAreOverdueAsync(
        Guid companyId,
        string queryText,
        DateTime asOfUtc,
        string sourceFilter,
        CancellationToken cancellationToken)
    {
        var date = DateOnly.FromDateTime(asOfUtc);
        var dayStart = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var completedAllocations = await LoadInvoiceAllocationSummariesAsync(
            companyId,
            PaymentStatuses.Completed,
            PaymentTypes.Incoming,
            null,
            asOfUtc.AddTicks(1),
            sourceFilter, cancellationToken);

        var rows = await FinanceOperationalReportService.OpenBookedCustomerInvoices(_dbContext, companyId, sourceFilter, dayStart.AddDays(1))
            .Where(x => x.DueUtc < dayStart && x.Amount > x.PaidAmount)
            .Select(x => new AgentInvoiceQueryRow(
                x.Id,
                x.CounterpartyId,
                x.Counterparty.Name,
                x.InvoiceNumber,
                x.DueUtc,
                x.Amount,
                x.Currency,
                x.PaidAmount))
            .ToListAsync(cancellationToken);

        var swedish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv";
        var items = rows
            .Select(row =>
            {
                var completed = completedAllocations.TryGetValue(row.Id, out var completedValue)
                    ? completedValue
                    : AllocationSummary.Empty;
                var remaining = FinanceOperationalReportService.RemainingBalance(row.Amount, row.PaidAmount);
                if (remaining <= 0m)
                {
                    return null;
                }

                var daysOverdue = date.DayNumber - DateOnly.FromDateTime(row.DueUtc).DayNumber;
                var agingBucket = ResolveAgingBucket(daysOverdue);
                var sourceRecordIds = DistinctIds([row.Id, .. completed.SourceRecordIds]);
                return new FinanceAgentQueryItemDto(
                    row.Id,
                    "invoice",
                    row.CounterpartyId,
                    row.CounterpartyName,
                    row.InvoiceNumber,
                    row.DueUtc,
                    remaining,
                    row.Currency,
                    swedish ? "Bokförd och förfallen." : "Booked and overdue.",
                    0,
                    daysOverdue,
                    agingBucket,
                    sourceRecordIds,
                    [
                        new FinanceAgentMetricComponentDto("original_amount", "Original amount", row.Amount, null, row.Amount, row.Currency, [row.Id]),
                        new FinanceAgentMetricComponentDto("completed_incoming_allocations", "Completed incoming allocations", completed.Amount, null, completed.Amount, row.Currency, completed.SourceRecordIds),
                        new FinanceAgentMetricComponentDto("remaining_balance", "Remaining balance", remaining, null, remaining, row.Currency, [row.Id])
                    ]);
            })
            .Where(x => x is not null)
            .OrderByDescending(x => x!.DaysOverdue)
            .ThenByDescending(x => x!.Amount)
            .ThenBy(x => x!.RecordId)
            .Select((item, index) => item! with { SortOrder = index + 1 })
            .ToArray();

        var currency = ResolveCurrency(items.Select(x => new FinanceAmountRow(x.Amount, x.Currency)));
        var sourceRecordIds = DistinctIds(items.SelectMany(x => x.SourceRecordIds));
        var totalOutstanding = items.Sum(x => x.Amount);

        return new FinanceAgentQueryResultDto(
            companyId,
            FinanceAgentQueryIntents.WhichCustomersAreOverdue,
            FinanceAgentQueryRouting.NormalizeQueryText(queryText),
            swedish ? $"Förfallna bokförda kundfakturor: {items.Length}."
                : $"Booked overdue customer invoices: {items.Length}.",
            currency,
            asOfUtc,
            new FinanceAgentQueryPeriodDto(asOfUtc, null, asOfUtc, null, null, "UTC"),
            items,
            [
                new FinanceAgentMetricComponentDto("overdue_receivables_total", "Overdue receivables total", totalOutstanding, null, totalOutstanding, currency, sourceRecordIds),
                new FinanceAgentMetricComponentDto("overdue_receivables_count", "Overdue receivables count", items.Length, null, items.Length, currency, sourceRecordIds)
            ],
            sourceRecordIds,
            sourceFilter);
    }

    private async Task<FinanceAgentQueryResultDto> ResolveWhyIsCashDownThisMonthAsync(
        Guid companyId,
        string queryText,
        DateTime asOfUtc,
        TimeZoneInfo timeZone,
        string sourceFilter,
        CancellationToken cancellationToken)
    {
        var monthWindow = ResolveMonthToDateWindow(asOfUtc, timeZone);
        var accounts = await _dbContext.FinanceAccounts
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .Select(x => new AccountRow(
                x.Id,
                x.Code,
                x.Name,
                x.AccountType,
                x.OpeningBalance,
                x.Currency))
            .ToListAsync(cancellationToken);

        var cashAccountIds = accounts
            .Where(x => IsCashAccount(x.Name, x.Code, x.AccountType) || string.Equals(x.AccountType, "asset", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Id)
            .ToArray();

        var currentRows = await LoadCashMovementRowsAsync(companyId, cashAccountIds, monthWindow.WindowStartUtc, monthWindow.WindowEndUtc, sourceFilter, cancellationToken);
        var comparisonRows = await LoadCashMovementRowsAsync(companyId, cashAccountIds, monthWindow.ComparisonStartUtc!.Value, monthWindow.ComparisonEndUtc!.Value, sourceFilter, cancellationToken);

        var currency = ResolveCurrency(
            currentRows.Select(x => new FinanceAmountRow(x.Amount, x.Currency))
                .Concat(comparisonRows.Select(x => new FinanceAmountRow(x.Amount, x.Currency))));

        var netCurrent = Math.Round(currentRows.Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
        var netPrevious = Math.Round(comparisonRows.Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
        var inflowsCurrent = Math.Round(currentRows.Where(x => x.Amount > 0m).Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
        var inflowsPrevious = Math.Round(comparisonRows.Where(x => x.Amount > 0m).Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
        var outflowsCurrent = Math.Round(-currentRows.Where(x => x.Amount < 0m).Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);
        var outflowsPrevious = Math.Round(-comparisonRows.Where(x => x.Amount < 0m).Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero);

        var categoryComponents = BuildCashMovementCategoryComponents(currentRows, comparisonRows, currency)
            .OrderBy(x => x.Delta)
            .ThenBy(x => x.ComponentKey, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToArray();

        var items = categoryComponents
            .Where(x => x.Delta < 0m)
            .Select((component, index) => new FinanceAgentQueryItemDto(
                null,
                "cash_movement_category",
                null,
                null,
                component.ComponentKey,
                null,
                component.Delta,
                component.Currency,
                BuildCashMovementReason(component),
                index + 1,
                null,
                null,
                component.SourceRecordIds,
                [component]))
            .ToArray();

        var headlineDrivers = categoryComponents
            .Where(x => x.Delta < 0m)
            .Take(2)
            .Select(x => $"{x.Label} ({x.Delta:0.00} {x.Currency})")
            .ToArray();
        var netDelta = Math.Round(netCurrent - netPrevious, 2, MidpointRounding.AwayFromZero);
        var summary = headlineDrivers.Length == 0
            ? $"Net cash movement changed by {netDelta:0.00} {currency} month-to-date versus the same number of days in the prior month."
            : $"Net cash movement is down by {Math.Abs(Math.Min(netDelta, 0m)):0.00} {currency} month-to-date versus the same number of days in the prior month. Largest drivers: {string.Join(" and ", headlineDrivers)}.";

        var sourceRecordIds = DistinctIds(currentRows.Select(x => x.Id).Concat(comparisonRows.Select(x => x.Id)));
        return new FinanceAgentQueryResultDto(
            companyId,
            FinanceAgentQueryIntents.WhyIsCashDownThisMonth,
            FinanceAgentQueryRouting.NormalizeQueryText(queryText),
            summary,
            currency,
            asOfUtc,
            new FinanceAgentQueryPeriodDto(
                asOfUtc,
                monthWindow.WindowStartUtc,
                monthWindow.WindowEndUtc,
                monthWindow.ComparisonStartUtc,
                monthWindow.ComparisonEndUtc,
                timeZone.Id),
            items,
            new[]
            {
                new FinanceAgentMetricComponentDto("net_cash_movement", "Net cash movement", netCurrent, netPrevious, netDelta, currency, sourceRecordIds),
                new FinanceAgentMetricComponentDto("cash_inflows", "Cash inflows", inflowsCurrent, inflowsPrevious, inflowsCurrent - inflowsPrevious, currency, DistinctIds(currentRows.Where(x => x.Amount > 0m).Select(x => x.Id).Concat(comparisonRows.Where(x => x.Amount > 0m).Select(x => x.Id)))),
                new FinanceAgentMetricComponentDto("cash_outflows", "Cash outflows", -outflowsCurrent, -outflowsPrevious, outflowsPrevious - outflowsCurrent, currency, DistinctIds(currentRows.Where(x => x.Amount < 0m).Select(x => x.Id).Concat(comparisonRows.Where(x => x.Amount < 0m).Select(x => x.Id))))
            }.Concat(categoryComponents).ToArray(),
            sourceRecordIds,
            sourceFilter);
    }

}

