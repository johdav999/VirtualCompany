using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Approvals;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Finance;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Auth;
using VirtualCompany.Infrastructure.Persistence;
using Xunit;

namespace VirtualCompany.Api.Tests;

public sealed class FinancePolicyAndMutationIntegrationTests : IDisposable
{
    private readonly TestWebApplicationFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Internal_finance_write_endpoints_mutate_records_for_authorized_tenant()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.Subject, seed.Email, seed.DisplayName);

        var invoiceResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/invoices/{seed.InvoiceId}/approval-status",
            new { Status = "approved" });
        var transactionResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/transactions/{seed.TransactionId}/category",
            new { Category = "software_subscriptions" });

        Assert.Equal(HttpStatusCode.OK, invoiceResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, transactionResponse.StatusCode);

        var invoice = await invoiceResponse.Content.ReadFromJsonAsync<InvoiceResponse>();
        var transaction = await transactionResponse.Content.ReadFromJsonAsync<TransactionResponse>();
        Assert.NotNull(invoice);
        Assert.NotNull(transaction);
        Assert.Equal("approved", invoice!.Status);
        Assert.Equal("software_subscriptions", transaction!.TransactionType);

        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Equal(
            "approved",
            await dbContext.FinanceInvoices
                .IgnoreQueryFilters()
                .Where(x => x.Id == seed.InvoiceId)
                .Select(x => x.Status)
                .SingleAsync());
        Assert.Equal(
            "software_subscriptions",
            await dbContext.FinanceTransactions
                .IgnoreQueryFilters()
                .Where(x => x.Id == seed.TransactionId)
                .Select(x => x.TransactionType)
                .SingleAsync());
    }

    [Fact]
    public async Task Internal_finance_transaction_category_update_returns_validation_problem_for_invalid_category()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.Subject, seed.Email, seed.DisplayName);

        var response = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/transactions/{seed.TransactionId}/category",
            new { Category = "unsupported-category" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<ValidationProblemResponse>();
        Assert.NotNull(payload);
        Assert.True(payload!.Errors.ContainsKey("Category"));

        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Equal(
            "customer_payment",
            await dbContext.FinanceTransactions.IgnoreQueryFilters().Where(x => x.Id == seed.TransactionId).Select(x => x.TransactionType).SingleAsync());
    }

    [Fact]
    public async Task Internal_finance_counterparty_create_returns_validation_problem_for_negative_credit_limit()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.Subject, seed.Email, seed.DisplayName);

        var response = await client.PostAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/customers",
            new
            {
                Name = "Invalid Credit Customer",
                Email = "finance@invalid-credit.example",
                PaymentTerms = "Net30",
                CreditLimit = -5m,
                PreferredPaymentMethod = "bank_transfer",
                DefaultAccountMapping = "1100"
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<ValidationProblemResponse>();
        Assert.NotNull(payload);
        Assert.True(payload!.Errors.ContainsKey("CreditLimit"));
    }

    [Fact]
    public async Task Internal_finance_invoice_pending_approval_update_runs_review_workflow_and_exposes_updated_detail_state()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.Subject, seed.Email, seed.DisplayName);

        var updateResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/invoices/{seed.InvoiceId}/approval-status",
            new { Status = "pending_approval" });

        Assert.True(updateResponse.StatusCode == HttpStatusCode.OK, await updateResponse.Content.ReadAsStringAsync());

        var invoice = await updateResponse.Content.ReadFromJsonAsync<InvoiceResponse>();
        Assert.NotNull(invoice);
        Assert.Equal("pending_approval", invoice!.Status);

        var detailResponse = await client.GetAsync($"/internal/companies/{seed.CompanyId}/finance/invoices/{seed.InvoiceId}");
        Assert.Equal(HttpStatusCode.OK, detailResponse.StatusCode);

        var detail = await detailResponse.Content.ReadFromJsonAsync<FinanceInvoiceDetailResponse>();
        Assert.NotNull(detail);
        Assert.Equal("pending_approval", detail!.Status);
        Assert.NotNull(detail.WorkflowContext);
        Assert.Equal("awaiting_approval", detail.WorkflowContext!.ReviewTaskStatus);
    }

    [Fact]
    public async Task Invoice_review_applies_the_same_approval_to_new_and_previously_approved_invoices()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var owner = CreateAuthenticatedClient(seed.Subject, seed.Email, seed.DisplayName);
        using var reviewer = CreateAuthenticatedClient(seed.ApproverSubject, seed.ApproverEmail, seed.ApproverDisplayName);
        var invoicePath = $"/internal/companies/{seed.CompanyId}/finance/invoices/{seed.InvoiceId}";
        using var requested = await owner.PatchAsJsonAsync($"{invoicePath}/approval-status", new { status = "pending_approval" });
        Assert.Equal(HttpStatusCode.OK, requested.StatusCode);

        var pending = Assert.IsType<FinanceInvoiceDetailResponse>(await owner.GetFromJsonAsync<FinanceInvoiceDetailResponse>(invoicePath));
        var approvalId = Assert.IsType<Guid>(pending.WorkflowContext?.ApprovalRequestId);
        var approvalPath = $"/api/companies/{seed.CompanyId}/approvals/{approvalId}";
        var approval = Assert.IsType<ApprovalRequestDto>(await reviewer.GetFromJsonAsync<ApprovalRequestDto>(approvalPath));
        var step = Assert.Single(approval.Steps);
        using var decided = await reviewer.PostAsJsonAsync($"{approvalPath}/decisions",
            new { decision = "approve", stepId = step.Id, reviewToken = approval.Review!.Token });
        Assert.True(decided.IsSuccessStatusCode, await decided.Content.ReadAsStringAsync());
        await AssertReadyToPrepareAccountingAsync();

        // Recreate the state left behind by the old handler after recording an approval.
        await _factory.SeedAsync(async db =>
        {
            var invoice = await db.FinanceInvoices.IgnoreQueryFilters().SingleAsync(item => item.Id == seed.InvoiceId);
            db.Entry(invoice).Property(item => item.Status).CurrentValue = "pending_approval";
            db.Entry(invoice).Property(item => item.UpdatedUtc).CurrentValue = approval.CreatedAt.AddTicks(-1);
            var task = await db.WorkTasks.IgnoreQueryFilters().SingleAsync(item => item.Id == approval.TargetEntityId);
            task.UpdateStatus(WorkTaskStatus.InProgress);
        });

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var recovered = await owner.PatchAsJsonAsync($"{invoicePath}/approval-status", new { status = "pending_approval" });
            Assert.True(recovered.IsSuccessStatusCode, await recovered.Content.ReadAsStringAsync());
            await AssertReadyToPrepareAccountingAsync();
        }

        var completed = Assert.IsType<ApprovalRequestDto>(await reviewer.GetFromJsonAsync<ApprovalRequestDto>(approvalPath));
        Assert.False(completed.Review!.ProposalChanged);
        Assert.Equal("approved", completed.Status);
        await _factory.SeedAsync(async db =>
        {
            Assert.Equal(approvalId, Assert.Single(await db.ApprovalRequests.IgnoreQueryFilters()
                .Where(item => item.CompanyId == seed.CompanyId && item.ApprovalType == "invoice_review").ToListAsync()).Id);
            Assert.False(await db.LedgerEntries.IgnoreQueryFilters().AnyAsync(item => item.CompanyId == seed.CompanyId));
        });

        async Task AssertReadyToPrepareAccountingAsync()
        {
            var invoice = Assert.IsType<FinanceInvoiceDetailResponse>(await owner.GetFromJsonAsync<FinanceInvoiceDetailResponse>(invoicePath));
            Assert.Equal("approved", invoice.Status);
            Assert.Equal("draft", invoice.PostingStatus);
            Assert.Equal(approvalId, invoice.WorkflowContext?.ApprovalRequestId);
            Assert.True(invoice.Accounting?.CanSubmit);
            Assert.False(invoice.Accounting?.CanPost);
        }
    }

    [Fact]
    public async Task Internal_finance_write_endpoints_reject_cross_tenant_record_mutations()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.Subject, seed.Email, seed.DisplayName);

        var invoiceResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/invoices/{seed.OtherInvoiceId}/approval-status",
            new { Status = "approved" });
        var transactionResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/transactions/{seed.OtherTransactionId}/category",
            new { Category = "software_subscriptions" });

        Assert.Equal(HttpStatusCode.Forbidden, invoiceResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, transactionResponse.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Equal(
            "open",
            await dbContext.FinanceInvoices
                .IgnoreQueryFilters()
                .Where(x => x.Id == seed.OtherInvoiceId)
                .Select(x => x.Status)
                .SingleAsync());
        Assert.Equal(
            "customer_payment",
            await dbContext.FinanceTransactions
                .IgnoreQueryFilters()
                .Where(x => x.Id == seed.OtherTransactionId)
                .Select(x => x.TransactionType)
                .SingleAsync());
    }

    [Fact]
    public async Task Internal_finance_write_endpoints_allow_finance_approver_to_change_invoice_status_but_not_transaction_category()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.ApproverSubject, seed.ApproverEmail, seed.ApproverDisplayName);

        var invoiceResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/invoices/{seed.InvoiceId}/approval-status",
            new { Status = "approved" });
        var transactionResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/transactions/{seed.TransactionId}/category",
            new { Category = "software_subscriptions" });

        Assert.Equal(HttpStatusCode.OK, invoiceResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, transactionResponse.StatusCode);

        var invoice = await invoiceResponse.Content.ReadFromJsonAsync<InvoiceResponse>();
        Assert.NotNull(invoice);
        Assert.Equal("approved", invoice!.Status);

        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Equal(
            "approved",
            await dbContext.FinanceInvoices.IgnoreQueryFilters().Where(x => x.Id == seed.InvoiceId).Select(x => x.Status).SingleAsync());
        Assert.Equal(
            "customer_payment",
            await dbContext.FinanceTransactions.IgnoreQueryFilters().Where(x => x.Id == seed.TransactionId).Select(x => x.TransactionType).SingleAsync());
    }

    [Fact]
    public async Task Internal_finance_counterparty_endpoints_round_trip_customer_and_supplier_master_data()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.Subject, seed.Email, seed.DisplayName);

        var createCustomer = await client.PostAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/customers",
            new
            {
                Name = "Fourth Coffee",
                Email = "finance@fourthcoffee.example",
                PaymentTerms = "Net45",
                TaxId = "SE556677-8899",
                CreditLimit = 25000m,
                PreferredPaymentMethod = "bank_transfer",
                DefaultAccountMapping = "1100"
            });
        var createSupplier = await client.PostAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/suppliers",
            new
            {
                Name = "Litware Services",
                Email = "ap@litware.example",
                PaymentTerms = "Net15",
                TaxId = "SE998877-6655",
                CreditLimit = 0m,
                PreferredPaymentMethod = "bank_transfer",
                DefaultAccountMapping = "2000"
            });

        Assert.Equal(HttpStatusCode.OK, createCustomer.StatusCode);
        Assert.Equal(HttpStatusCode.OK, createSupplier.StatusCode);

        var customer = await createCustomer.Content.ReadFromJsonAsync<CounterpartyResponse>();
        var supplier = await createSupplier.Content.ReadFromJsonAsync<CounterpartyResponse>();
        Assert.NotNull(customer);
        Assert.NotNull(supplier);
        Assert.Equal("Net45", customer!.PaymentTerms);
        Assert.Equal("SE556677-8899", customer.TaxId);
        Assert.Equal(25000m, customer.CreditLimit);
        Assert.Equal("bank_transfer", customer.PreferredPaymentMethod);
        Assert.Equal("1100", customer.DefaultAccountMapping);
        Assert.Equal("Net15", supplier!.PaymentTerms);
        Assert.Equal("SE998877-6655", supplier.TaxId);
        Assert.Equal(0m, supplier.CreditLimit);
        Assert.Equal("bank_transfer", supplier.PreferredPaymentMethod);
        Assert.Equal("2000", supplier.DefaultAccountMapping);

        var updateSupplier = await client.PutAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/suppliers/{supplier!.Id}",
            new
            {
                supplier.Name,
                supplier.Email,
                PaymentTerms = "Net30",
                TaxId = "SE998877-6655",
                CreditLimit = 5000m,
                PreferredPaymentMethod = "bank_transfer",
                DefaultAccountMapping = "2100"
            });
        Assert.Equal(HttpStatusCode.OK, updateSupplier.StatusCode);

        var customers = await client.GetFromJsonAsync<List<CounterpartyResponse>>($"/internal/companies/{seed.CompanyId}/finance/customers?limit=50");
        var suppliers = await client.GetFromJsonAsync<List<CounterpartyResponse>>($"/internal/companies/{seed.CompanyId}/finance/suppliers?limit=50");
        var customerDetail = await client.GetFromJsonAsync<CounterpartyResponse>($"/internal/companies/{seed.CompanyId}/finance/customers/{customer.Id}");
        var supplierDetail = await client.GetFromJsonAsync<CounterpartyResponse>($"/internal/companies/{seed.CompanyId}/finance/suppliers/{supplier.Id}");

        Assert.Contains(customers!, x =>
            x.Id == customer.Id &&
            x.PaymentTerms == "Net45" &&
            x.TaxId == "SE556677-8899" &&
            x.CreditLimit == 25000m &&
            x.PreferredPaymentMethod == "bank_transfer" &&
            x.DefaultAccountMapping == "1100");
        Assert.Contains(suppliers!, x =>
            x.Id == supplier.Id &&
            x.PaymentTerms == "Net30" &&
            x.TaxId == "SE998877-6655" &&
            x.CreditLimit == 5000m &&
            x.PreferredPaymentMethod == "bank_transfer" &&
            x.DefaultAccountMapping == "2100");
        Assert.Equal("Net45", customerDetail!.PaymentTerms);
        Assert.Equal("SE556677-8899", customerDetail.TaxId);
        Assert.Equal(25000m, customerDetail.CreditLimit);
        Assert.Equal("bank_transfer", customerDetail.PreferredPaymentMethod);
        Assert.Equal("1100", customerDetail.DefaultAccountMapping);
        Assert.Equal("Net30", supplierDetail!.PaymentTerms);
        Assert.Equal("SE998877-6655", supplierDetail.TaxId);
        Assert.Equal(5000m, supplierDetail.CreditLimit);
        Assert.Equal("bank_transfer", supplierDetail.PreferredPaymentMethod);
        Assert.Equal("2100", supplierDetail.DefaultAccountMapping);
    }

    [Fact]
    public async Task Internal_finance_write_endpoints_reject_employee_invoice_and_transaction_mutations()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.EmployeeSubject, seed.EmployeeEmail, seed.EmployeeDisplayName);

        var invoiceResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/invoices/{seed.InvoiceId}/approval-status",
            new { Status = "approved" });
        var transactionResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/transactions/{seed.TransactionId}/category",
            new { Category = "software_subscriptions" });

        Assert.Equal(HttpStatusCode.Forbidden, invoiceResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, transactionResponse.StatusCode);
    }

    [Fact]
    public async Task Internal_finance_write_endpoints_reject_invalid_invoice_state_transition()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.Subject, seed.Email, seed.DisplayName);

        var approveResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/invoices/{seed.InvoiceId}/approval-status",
            new { Status = "approved" });
        var reopenResponse = await client.PatchAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/invoices/{seed.InvoiceId}/approval-status",
            new { Status = "open" });

        Assert.Equal(HttpStatusCode.OK, approveResponse.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, reopenResponse.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>();
        Assert.Equal(
            "approved",
            await dbContext.FinanceInvoices
                .IgnoreQueryFilters()
                .Where(x => x.Id == seed.InvoiceId)
                .Select(x => x.Status)
                .SingleAsync());
    }

    [Fact]
    public async Task Finance_policy_configuration_is_retrievable_through_endpoint_and_typed_service()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.Subject, seed.Email, seed.DisplayName);
        var configuration = new FinancePolicyConfigurationDto(
            seed.CompanyId,
            "eur",
            12500m,
            7500m,
            true,
            -2500m,
            15000m,
            120,
            45);

        var saveResponse = await client.PutAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/policy-configuration",
            configuration);
        var getResponse = await client.GetAsync(
            $"/internal/companies/{seed.CompanyId}/finance/policy-configuration");

        Assert.Equal(HttpStatusCode.OK, saveResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);

        var saved = await saveResponse.Content.ReadFromJsonAsync<PolicyConfigurationResponse>();
        var retrieved = await getResponse.Content.ReadFromJsonAsync<PolicyConfigurationResponse>();
        Assert.NotNull(saved);
        Assert.NotNull(retrieved);
        Assert.Equal(seed.CompanyId, retrieved!.CompanyId);
        Assert.Equal("EUR", retrieved.ApprovalCurrency);
        Assert.Equal(12500m, retrieved.InvoiceApprovalThreshold);
        Assert.Equal(7500m, retrieved.BillApprovalThreshold);
        Assert.Equal(-2500m, retrieved.AnomalyDetectionLowerBound);
        Assert.Equal(15000m, retrieved.AnomalyDetectionUpperBound);
        Assert.Equal(120, retrieved.CashRunwayWarningThresholdDays);
        Assert.Equal(45, retrieved.CashRunwayCriticalThresholdDays);
        Assert.Equal(saved, retrieved);

        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ICompanyContextAccessor>().SetCompanyId(seed.CompanyId);
        var policyService = scope.ServiceProvider.GetRequiredService<IFinancePolicyConfigurationService>();
        var typedConfiguration = await policyService.GetPolicyConfigurationAsync(
            new GetFinancePolicyConfigurationQuery(seed.CompanyId),
            CancellationToken.None);

        Assert.Equal("EUR", typedConfiguration.ApprovalCurrency);
        Assert.Equal(retrieved.InvoiceApprovalThreshold, typedConfiguration.InvoiceApprovalThreshold);
        Assert.Equal(retrieved.AnomalyDetectionLowerBound, typedConfiguration.AnomalyDetectionLowerBound);
        Assert.Equal(retrieved.CashRunwayCriticalThresholdDays, typedConfiguration.CashRunwayCriticalThresholdDays);
    }

    [Fact]
    public async Task Finance_policy_configuration_rejects_invalid_control_bounds()
    {
        var seed = await SeedFinanceWriteCompanyAsync();
        using var client = CreateAuthenticatedClient(seed.Subject, seed.Email, seed.DisplayName);

        var response = await client.PutAsJsonAsync(
            $"/internal/companies/{seed.CompanyId}/finance/policy-configuration",
            new FinancePolicyConfigurationDto(
                seed.CompanyId,
                "USD",
                12500m,
                7500m,
                true,
                15000m,
                -2500m,
                120,
                45));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<FinanceWriteEndpointSeed> SeedFinanceWriteCompanyAsync()
    {
        var userId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var subject = $"finance-writer-{Guid.NewGuid():N}";
        var email = $"{subject}@example.com";
        const string displayName = "Finance Writer";
        var approverSubject = $"finance-approver-{Guid.NewGuid():N}";
        var approverEmail = $"{approverSubject}@example.com";
        const string approverDisplayName = "Finance Approver";
        var approverUserId = Guid.NewGuid();
        var employeeSubject = $"finance-employee-{Guid.NewGuid():N}";
        var employeeEmail = $"{employeeSubject}@example.com";
        const string employeeDisplayName = "Finance Employee";

        var invoiceId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();
        var otherInvoiceId = Guid.NewGuid();
        var otherTransactionId = Guid.NewGuid();

        await _factory.SeedAsync(dbContext =>
        {
            dbContext.Users.AddRange(
                new User(userId, email, displayName, "dev-header", subject),
                new User(approverUserId, approverEmail, approverDisplayName, "dev-header", approverSubject),
                new User(Guid.NewGuid(), employeeEmail, employeeDisplayName, "dev-header", employeeSubject));
            dbContext.Companies.AddRange(
                new Company(companyId, "Finance Write Company"),
                new Company(otherCompanyId, "Other Finance Write Company"));
            dbContext.CompanyMemberships.Add(new CompanyMembership(
                Guid.NewGuid(),
                companyId,
                userId,
                CompanyMembershipRole.Owner,
                CompanyMembershipStatus.Active));
            dbContext.CompanyMemberships.Add(new CompanyMembership(
                Guid.NewGuid(),
                companyId,
                approverUserId,
                CompanyMembershipRole.FinanceApprover,
                CompanyMembershipStatus.Active));
            dbContext.CompanyMemberships.Add(new CompanyMembership(
                Guid.NewGuid(),
                companyId,
                dbContext.Users.Local.Single(x => x.Email == employeeEmail).Id,
                CompanyMembershipRole.Employee,
                CompanyMembershipStatus.Active));

            SeedFinanceRecords(dbContext, companyId, invoiceId, transactionId);
            SeedFinanceRecords(dbContext, otherCompanyId, otherInvoiceId, otherTransactionId);
            return Task.CompletedTask;
        });

        return new FinanceWriteEndpointSeed(
            companyId,
            otherCompanyId,
            invoiceId,
            transactionId,
            otherInvoiceId,
            otherTransactionId,
            subject,
            email,
            displayName,
            approverSubject,
            approverEmail,
            approverDisplayName,
            employeeSubject,
            employeeEmail,
            employeeDisplayName);
    }

    private static void SeedFinanceRecords(
        VirtualCompanyDbContext dbContext,
        Guid companyId,
        Guid invoiceId,
        Guid transactionId)
    {
        dbContext.Companies.Local.Single(company => company.Id == companyId)
            .SetFinanceSeedStatus(FinanceSeedingState.Seeded, DateTime.UtcNow, DateTime.UtcNow);

        var accountId = Guid.NewGuid();
        var counterpartyId = Guid.NewGuid();

        dbContext.FinanceAccounts.Add(new FinanceAccount(
            accountId,
            companyId,
            "1000",
            "Operating Cash",
            "asset",
            "USD",
            1000m,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        dbContext.FinanceCounterparties.Add(new FinanceCounterparty(
            counterpartyId,
            companyId,
            "Customer",
            "customer",
            "customer@example.com"));
        dbContext.FinanceInvoices.Add(new FinanceInvoice(
            invoiceId,
            companyId,
            counterpartyId,
            $"INV-{invoiceId:N}"[..16],
            new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc),
            2000m,
            "USD",
            "open"));
        dbContext.FinanceTransactions.Add(new FinanceTransaction(
            transactionId,
            companyId,
            accountId,
            counterpartyId,
            invoiceId,
            null,
            new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc),
            "customer_payment",
            2000m,
            "USD",
            "Customer payment",
            $"PAY-{transactionId:N}"[..20]));
    }

    private HttpClient CreateAuthenticatedClient(string subject, string email, string displayName)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.SubjectHeader, subject);
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.EmailHeader, email);
        client.DefaultRequestHeaders.Add(DevHeaderAuthenticationDefaults.DisplayNameHeader, displayName);
        return client;
    }

    private sealed record FinanceWriteEndpointSeed(
        Guid CompanyId,
        Guid OtherCompanyId,
        Guid InvoiceId,
        Guid TransactionId,
        Guid OtherInvoiceId,
        Guid OtherTransactionId,
        string Subject,
        string Email,
        string DisplayName,
        string ApproverSubject,
        string ApproverEmail,
        string ApproverDisplayName,
        string EmployeeSubject,
        string EmployeeEmail,
        string EmployeeDisplayName);

    private sealed class InvoiceResponse
    {
        public Guid Id { get; set; }
        public string Status { get; set; } = string.Empty;
    }

    private sealed class TransactionResponse
    {
        public Guid Id { get; set; }
        public string TransactionType { get; set; } = string.Empty;
    }

    private sealed class CounterpartyResponse
    {
        public Guid Id { get; set; }
        public string CounterpartyType { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? PaymentTerms { get; set; }
        public string? TaxId { get; set; }
        public decimal? CreditLimit { get; set; }
        public string? PreferredPaymentMethod { get; set; }
        public string? DefaultAccountMapping { get; set; }
    }

    private sealed record PolicyConfigurationResponse(
        Guid CompanyId,
        string ApprovalCurrency,
        decimal InvoiceApprovalThreshold,
        decimal BillApprovalThreshold,
        bool RequireCounterpartyForTransactions,
        decimal AnomalyDetectionLowerBound,
        decimal AnomalyDetectionUpperBound,
        int CashRunwayWarningThresholdDays,
        int CashRunwayCriticalThresholdDays);

    private sealed class ValidationProblemResponse
    {
        public string? Title { get; set; }
        public string? Detail { get; set; }
        public Dictionary<string, string[]> Errors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
