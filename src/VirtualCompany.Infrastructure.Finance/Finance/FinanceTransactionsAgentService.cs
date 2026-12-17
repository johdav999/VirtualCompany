using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Agents;
using VirtualCompany.Application.Auditing;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;
using VirtualCompany.Shared;

namespace VirtualCompany.Infrastructure.Finance;

public sealed partial class FinanceTransactionsAgentService(
    VirtualCompanyDbContext db,
    ICompanyContextAccessor companyContext,
    IBankStatementImportCenterService statementImports,
    IAdvancedReconciliationReadService reconciliation,
    IAdvancedReconciliationCommandService reconciliationCommands) : IFinanceTransactionsAgentService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<InternalToolExecutionResponse> ExecuteAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        if (!FinanceTransactionsAgentToolIds.All.Contains(request.ToolName) ||
            request.ActionKind != FinanceTransactionsAgentToolIds.ActionFor(request.ToolName) ||
            request.CompanyId == Guid.Empty || request.ActorUserId.GetValueOrDefault() == Guid.Empty ||
            companyContext.CompanyId is Guid active && active != request.CompanyId)
            return Failure("finance_transaction_scope_invalid",
                "Open an authorized Finance workspace to review this transaction.",
                "Öppna en behörig ekonomivy för att granska transaktionen.");

        var company = request.CompanyId;
        var actor = request.ActorUserId!.Value;
        try
        {
            var role = await ReadRoleAsync(company, actor, ct);
            if (!FinanceAccess.CanView(role?.ToStorageValue()))
                return Failure("finance_transaction_access_denied", "Finance access is required.", "Ekonomibehörighet krävs.");

            var reviewedBy = (Guid?)null;
            if (FinanceTransactionsAgentToolIds.Commands.Contains(request.ToolName))
            {
                if (!FinanceAccess.CanEdit(role?.ToStorageValue()))
                    return Failure("finance_transaction_access_denied", "Finance edit access is required.", "Redigeringsbehörighet för Ekonomi krävs.");
                reviewedBy = await ResolveReviewerAsync(request, ct);
                if (reviewedBy is null)
                    return Failure("finance_transaction_approval_required",
                        "A Finance approver must review this exact action.", "En ekonomigodkännare behöver granska den här exakta åtgärden.");
            }

            return request.ToolName switch
            {
                FinanceTransactionsAgentToolIds.ReviewImportRows => ReadImportRows(request, await ReadJobAsync(request, ct)),
                FinanceTransactionsAgentToolIds.DecideImportConflict => await DecideImportConflictAsync(request, actor, ct),
                FinanceTransactionsAgentToolIds.PreviewReconciliation => await PreviewAsync(request, actor, ct),
                FinanceTransactionsAgentToolIds.ProposeReconciliation => await ProposeAsync(request, actor, ct),
                FinanceTransactionsAgentToolIds.ApplyReconciliation => await ApplyAsync(request, reviewedBy!.Value, ct),
                _ => throw new ArgumentException("Unsupported transaction action.")
            };
        }
        catch (KeyNotFoundException)
        {
            return Failure("finance_transaction_record_unavailable", "The requested record is unavailable in this company.",
                "Den begärda posten är inte tillgänglig för det här företaget.", "not_found");
        }
        catch (UnauthorizedAccessException)
        {
            return Failure("finance_transaction_access_denied", "The current Finance access does not permit this action.",
                "Den aktuella ekonomibehörigheten tillåter inte åtgärden.", "forbidden");
        }
        catch (BankStatementImportOperationException ex)
        {
            return ex.ReasonCode == BankStatementImportReasonCodes.VersionConflict
                ? Stale(ex.ReasonCode)
                : Failure(ex.ReasonCode, "Open the statement import to review the row and its current status.",
                    "Öppna kontoutdragsimporten för att granska raden och dess aktuella status.");
        }
        catch (FinanceValidationException ex)
        {
            var code = ValidationReason(ex);
            return code is AdvancedReconciliationReasonCodes.RecordVersionConflict or AdvancedReconciliationReasonCodes.GroupVersionConflict or
                AdvancedReconciliationReasonCodes.RuleVersionConflict ? Stale(code) :
                Failure(code, "Review the reconciliation graph and any remaining exceptions before proceeding.",
                    "Granska avstämningsförslaget och återstående avvikelser innan du fortsätter.");
        }
        catch (AccountingPostingException ex)
        {
            return Failure(ex.ReasonCode, "Accounting policy blocked this action. Open the reconciliation workspace for details.",
                "Bokföringspolicyn blockerade åtgärden. Öppna avstämningsvyn för detaljer.");
        }
        catch (DbUpdateConcurrencyException)
        {
            return Stale("finance_transaction_state_changed");
        }
        catch (InvalidOperationException)
        {
            return Stale("finance_transaction_state_changed");
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException)
        {
            return Failure("finance_transaction_input_invalid", "Check the selected records, amounts and review evidence.",
                "Kontrollera valda poster, belopp och granskningsunderlag.");
        }
    }

    private Task<CompanyMembershipRole?> ReadRoleAsync(Guid company, Guid actor, CancellationToken ct) =>
        db.CompanyMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == company && item.UserId == actor && item.Status == CompanyMembershipStatus.Active)
            .Select(item => (CompanyMembershipRole?)item.Role).SingleOrDefaultAsync(ct);

    private async Task<Guid?> ResolveReviewerAsync(InternalToolExecutionRequest request, CancellationToken ct)
    {
        if (request.ExecutionId == Guid.Empty || request.ApprovedRequestId is not Guid approvalId || approvalId == Guid.Empty)
            return null;
        var approval = await db.ApprovalRequests.IgnoreQueryFilters().AsNoTracking().Include(item => item.Steps)
            .SingleOrDefaultAsync(item => item.CompanyId == request.CompanyId && item.AgentId == request.AgentId &&
                item.RequestedByUserId == request.ActorUserId && item.Id == approvalId && item.ToolName == request.ToolName &&
                item.TargetEntityType == "action" && item.TargetEntityId == request.ExecutionId &&
                item.Status == ApprovalRequestStatus.Approved, ct);
        if (approval is null) return null;
        var attempt = await db.ToolExecutionAttempts.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == request.CompanyId && item.AgentId == request.AgentId &&
                item.Id == request.ExecutionId && item.ApprovalRequestId == approvalId && item.ToolName == request.ToolName &&
                item.ActionType == ToolActionType.Execute && item.Scope == "finance", ct);
        if (attempt is null || !JsonNode.DeepEquals(ToObject(attempt.RequestPayload), ToObject(request.Payload))) return null;
        var reviewer = approval.Steps.Where(step => step.Status == ApprovalStepStatus.Approved)
            .OrderBy(step => step.SequenceNo).LastOrDefault()?.DecidedByUserId;
        return reviewer is Guid reviewerId && FinanceAccess.CanApproveInvoices((await ReadRoleAsync(request.CompanyId, reviewerId, ct))?.ToStorageValue())
            ? reviewer : null;
    }

    private static JsonObject ToObject(IReadOnlyDictionary<string, JsonNode?> values) =>
        new(values.Select(item => KeyValuePair.Create(item.Key, item.Value?.DeepClone())));

    private async Task<BankStatementImportJobDto> ReadJobAsync(InternalToolExecutionRequest request, CancellationToken ct) =>
        await statementImports.GetJobAsync(request.CompanyId, Id(request.Payload, "jobId"), ct) ?? throw new KeyNotFoundException();

    private static InternalToolExecutionResponse ReadImportRows(InternalToolExecutionRequest request, BankStatementImportJobDto job)
    {
        var outcome = OptionalText(request.Payload, "outcome", 40);
        if (outcome is not (null or "exceptions" or BankStatementImportRowOutcomes.Accepted or BankStatementImportRowOutcomes.Imported or
            BankStatementImportRowOutcomes.Duplicate or BankStatementImportRowOutcomes.Error or
            BankStatementImportRowOutcomes.PaymentStatus or BankStatementImportRowOutcomes.Skipped))
            throw new ArgumentException("outcome");
        var skip = OptionalInt(request.Payload, "skip", 0, 0, 100000);
        var take = OptionalInt(request.Payload, "take", 20, 1, 50);
        var matching = job.Rows.Where(row => outcome is null || (outcome == "exceptions" ? NeedsReview(row) : row.Outcome == outcome)).ToArray();
        var rows = matching.Skip(skip).Take(take).ToArray();
        return Success(new
        {
            Job = JobSummary(job), Outcome = outcome, MatchingRows = matching.Length, Skip = skip, Take = take,
            Rows = rows.Select(row => SafeRow(request.CompanyId, job.Id, row)).ToArray(),
            Path = ImportPath(request.CompanyId, job.Id), ReconciliationPath = ReconciliationPath(request.CompanyId),
            Items = new[] { Source(FinancePlanningReferenceTypes.StatementImport, job.Id, ImportPath(request.CompanyId, job.Id)) }
                .Concat(rows.Select(row => Source(FinancePlanningReferenceTypes.StatementImportRow,
                    row.Id, ImportPath(request.CompanyId, job.Id)))).ToArray()
        }, "Statement rows and their import outcomes are available for review.",
            "Kontoutdragsraderna och deras importutfall finns tillgängliga för granskning.");
    }

    private async Task<InternalToolExecutionResponse> DecideImportConflictAsync(InternalToolExecutionRequest request, Guid actor, CancellationToken ct)
    {
        var jobId = Id(request.Payload, "jobId");
        var rowId = Id(request.Payload, "rowId");
        var expectedVersion = RequiredLong(request.Payload, "expectedVersion");
        var reason = RequiredText(request.Payload, "reason", 500);
        var decision = RequiredText(request.Payload, "decision", 40);
        if (decision != BankStatementImportConflictDecisions.Skip) throw new ArgumentException("decision");
        var existing = await ReadJobAsync(request, ct);
        var before = existing.Rows.SingleOrDefault(item => item.Id == rowId) ?? throw new KeyNotFoundException();
        var replay = before.Outcome == BankStatementImportRowOutcomes.Skipped && await HasReceiptAsync(request, actor,
            "accounting.bank_statement_import.row_skipped", "bank_statement_import_job", jobId,
            values => values.GetValueOrDefault("rowId") == rowId.ToString("N"), ct);
        var job = replay ? existing : await statementImports.DecideConflictAsync(new(request.CompanyId, jobId, rowId, expectedVersion,
            decision, reason, actor, OperationOrigin(request)), ct);
        var row = job.Rows.Single(item => item.Id == rowId);
        return Success(new { Job = JobSummary(job), Row = SafeRow(request.CompanyId, job.Id, row), Replayed = replay,
            Path = ImportPath(request.CompanyId, job.Id), ReconciliationPath = ReconciliationPath(request.CompanyId) },
            "The reviewed skip decision is recorded. Any remaining rows stay in the import review.",
            "Det granskade beslutet att hoppa över raden finns registrerat. Eventuella återstående rader ligger kvar för importgranskning.");
    }

    private async Task<bool> HasReceiptAsync(InternalToolExecutionRequest request, Guid actor, string action, string type, Guid target,
        Func<IReadOnlyDictionary<string, string?>, bool> matches, CancellationToken ct)
    {
        var targetId = target.ToString("N");
        var origin = OperationOrigin(request);
        var rows = await db.AuditEvents.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.CompanyId == request.CompanyId && item.ActorId == actor && item.Action == action &&
                item.TargetType == type && item.TargetId == targetId && item.CorrelationId == origin &&
                item.Outcome == AuditEventOutcomes.Succeeded)
            .Select(item => item.Metadata).ToListAsync(ct);
        return rows.Any(matches);
    }

    private static string OperationOrigin(InternalToolExecutionRequest request) =>
        $"finance-transaction:{request.ExecutionId:N}:{request.ApprovedRequestId:N}";
    private static bool NeedsReview(BankStatementImportRowDto row) =>
        row.Outcome is BankStatementImportRowOutcomes.Duplicate or BankStatementImportRowOutcomes.Error;
    private static object JobSummary(BankStatementImportJobDto job) => new
    {
        job.Id, job.Version, job.Status, job.OriginalFileName, job.BankAccountName, job.Checksum, job.Currency,
        job.TotalRowCount, job.AcceptedRowCount, job.DuplicateRowCount, job.ErrorRowCount, job.ImportedRowCount, job.UpdatedUtc
    };
    private static object SafeRow(Guid company, Guid job, BankStatementImportRowDto row) => new
    {
        row.Id, row.RowNumber, row.Outcome, row.BookingDateUtc, row.ValueDateUtc, row.Amount, row.Currency,
        row.ReferenceText, row.Counterparty, row.IssueCode, row.IssueSeverity, row.ConflictDecision, CanSkip = NeedsReview(row),
        row.ImportedBankTransactionId, Path = row.ImportedBankTransactionId is Guid bank
            ? BankPath(company, bank) : ImportPath(company, job)
    };
    private static object Source(string type, Guid id, string path) => new { RecordType = type, RecordId = id, Path = path };
    private static string ImportPath(Guid company, Guid job) => $"/finance/transactions/imports?companyId={company:D}&jobId={job:D}";
    private static string ReconciliationPath(Guid company, Guid? group = null) =>
        $"/finance/accounting/reconciliation?companyId={company:D}" + (group.HasValue ? $"&groupId={group.Value:D}" : string.Empty);
    private static string BankPath(Guid company, Guid row) => $"/finance/accounting/reconciliation/{row:D}?companyId={company:D}";
    private static InternalToolExecutionResponse Success(object output, string en, string sv) =>
        InternalToolExecutionResponse.Succeeded(Text(en, sv), new() { ["transactions"] = JsonSerializer.SerializeToNode(output, Json) });
    private static InternalToolExecutionResponse Failure(string code, string en, string sv, string status = "rejected") =>
        InternalToolExecutionResponse.Failed(status, code, Text(en, sv));
    private static InternalToolExecutionResponse Stale(string code) =>
        Failure(code, "The reviewed evidence changed. Refresh the record and review the current version.",
            "Det granskade underlaget har ändrats. Läs in posten igen och granska den aktuella versionen.");
    private static string Text(string en, string sv) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sv" ? sv : en;

    private static string ValidationReason(FinanceValidationException error) =>
        new[] { AdvancedReconciliationReasonCodes.RecordVersionConflict, AdvancedReconciliationReasonCodes.RuleVersionConflict,
            AdvancedReconciliationReasonCodes.GroupVersionConflict, AdvancedReconciliationReasonCodes.UnbalancedGroup,
            AdvancedReconciliationReasonCodes.IdempotencyConflict }.FirstOrDefault(code => error.Message.Contains(code, StringComparison.Ordinal))
        ?? "finance_reconciliation_validation_failed";
}
