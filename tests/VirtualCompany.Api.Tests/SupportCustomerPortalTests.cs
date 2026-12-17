using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Api.Tests;

public sealed class SupportCustomerPortalTests : IDisposable
{
    private readonly TestWebApplicationFactory factory = new();
    private readonly Guid company = Guid.NewGuid(), foreign = Guid.NewGuid(), caseId = Guid.NewGuid(), actor = Guid.NewGuid();
    private const string Recipient = "customer@example.test";

    [Fact]
    public async Task Private_receipt_separates_participants_and_internal_notes_and_rejects_revoked_access()
    {
        await SeedCase();
        var token = await Issue();
        using var client = factory.CreateClient();
        using var anonymous = await client.GetAsync("api/public/support/case");
        Assert.Equal(HttpStatusCode.NotFound, anonymous.StatusCode);
        client.DefaultRequestHeaders.Add("X-Support-Case-Access", token);
        var view = await client.GetFromJsonAsync<SupportCustomerCaseView>("api/public/support/case");
        Assert.Equal(company, view!.CompanyId);
        Assert.Equal("Original message", Assert.Single(view.Messages).Body);
        Assert.True(view.CanRate);
        (await client.PostAsJsonAsync("api/public/support/case/rating", new SupportCustomerRatingRequest(5))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("api/public/support/case/rating", new SupportCustomerRatingRequest(1))).StatusCode);
        var update = new SupportCustomerReplyRequest(Guid.NewGuid(), "I still need help.");
        (await client.PostAsJsonAsync("api/public/support/case/replies", update)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("api/public/support/case/replies", update)).EnsureSuccessStatusCode();
        view = await client.GetFromJsonAsync<SupportCustomerCaseView>("api/public/support/case");
        Assert.Equal("Open", view!.Status);
        Assert.Single(view.Messages, x => x.Body == update.Body);
        Assert.False(view.CanRate);

        await factory.ExecuteScopeAsync(async scope =>
        {
            scope.ServiceProvider.GetRequiredService<ICompanyContextAccessor>().SetCompanyId(company);
            var service = scope.ServiceProvider.GetRequiredService<ISupportCustomerPortal>();
            Assert.Equal(new SupportCustomerFeedback(1, 1, 1), await service.FeedbackAsync(company, default));
            await service.ChangeAccessAsync(company, caseId, actor, true, default);
            Assert.Null(await service.ReceiptAsync(company, caseId, Recipient, "sv-SE", default));
        });
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("api/public/support/case")).StatusCode);
    }

    [Fact]
    public async Task Only_explicitly_published_answers_are_available_and_withdrawal_removes_them()
    {
        await SeedCase();
        var doc = new CompanyKnowledgeDocument(Guid.NewGuid(), company, "Internal working source", CompanyKnowledgeDocumentType.Reference,
            "fixture/help.md", null, "help.md", "text/markdown", ".md", 55, accessScope: new CompanyKnowledgeDocumentAccessScope(company, CompanyKnowledgeDocumentAccessScope.CompanyVisibility));
        doc.MarkScanClean(); doc.MarkProcessing(); doc.MarkProcessed(); doc.MarkIndexed("Private source detail", 1, 1, "test", "test", "v1", 3, "v1");
        await factory.SeedAsync(db => { db.Add(doc); return Task.CompletedTask; });
        using var publicClient = factory.CreateClient();
        var url = $"api/public/support/{company:D}/articles?q=invoice";
        Assert.Empty((await publicClient.GetFromJsonAsync<SupportCustomerArticleView[]>(url))!);
        Assert.False((await publicClient.PostAsJsonAsync("api/support/customer/articles", new SupportCustomerArticleInput(doc.Id, "Invoice copy", "Please reply to the billing email."))).IsSuccessStatusCode);
        await factory.ExecuteScopeAsync(async scope =>
        {
            scope.ServiceProvider.GetRequiredService<ICompanyContextAccessor>().SetCompanyId(company);
            var svc = scope.ServiceProvider.GetRequiredService<ISupportCustomerArticles>();
            await Assert.ThrowsAsync<KeyNotFoundException>(() => svc.PublishAsync(foreign, actor, new(doc.Id, "Invoice", "Private"), default));
            await svc.PublishAsync(company, actor, new(doc.Id, "Invoice copy", "Please reply to the billing email."), default);
        });
        var item = Assert.Single((await publicClient.GetFromJsonAsync<SupportCustomerArticleView[]>(url))!);
        Assert.Equal("Please reply to the billing email.", item.Answer);
        Assert.Empty((await publicClient.GetFromJsonAsync<SupportCustomerArticleView[]>($"api/public/support/{foreign:D}/articles"))!);
        await factory.ExecuteScopeAsync(async scope =>
        {
            scope.ServiceProvider.GetRequiredService<ICompanyContextAccessor>().SetCompanyId(company);
            await scope.ServiceProvider.GetRequiredService<ISupportCustomerArticles>().WithdrawAsync(company, actor, item.Id, default);
        });
        Assert.Empty((await publicClient.GetFromJsonAsync<SupportCustomerArticleView[]>(url))!);
    }

    [Fact]
    public async Task Initial_receipt_requires_the_reviewed_text_and_queues_once_without_closing_the_case()
    {
        await SeedCase();
        await factory.ExecuteScopeAsync(async scope =>
        {
            var services = scope.ServiceProvider;
            services.GetRequiredService<IConfiguration>()["SupportCustomerPortal:WebOrigin"] = "https://support.example.test";
            services.GetRequiredService<ICompanyContextAccessor>().SetCompanyId(company);
            var db = services.GetRequiredService<VirtualCompanyDbContext>();
            var c = await db.SupportCases.SingleAsync(x => x.Id == caseId);
            c.SetStatus(SupportCaseStatuses.Reopened);
            await db.SaveChangesAsync();
            var portal = services.GetRequiredService<ISupportCustomerPortal>();
            var preview = (await portal.AccessAsync(company, caseId, default)).ReceiptPreview;
            Assert.NotNull(preview);
            await Assert.ThrowsAsync<InvalidOperationException>(() => portal.AcknowledgeAsync(company, caseId, actor, "changed", default));
            await portal.AcknowledgeAsync(company, caseId, actor, preview!, default);
            await portal.AcknowledgeAsync(company, caseId, actor, preview!, default);
            Assert.Single(await db.CompanyOutboxMessages.Where(x => x.CompanyId == company && x.Topic == "support.reply.delivery_requested").ToListAsync());
            Assert.Null((await db.SupportCases.AsNoTracking().SingleAsync(x => x.Id == caseId)).FirstResponseSentUtc);
        });
    }

    [Fact]
    public async Task Expiration_invalidates_the_old_token_even_after_a_new_receipt_is_issued()
    {
        await SeedCase();
        var original = await Issue();
        await factory.ExecuteDbContextAsync(async db =>
        {
            var grant = await db.Set<SupportCustomerAccess>().IgnoreQueryFilters().SingleAsync(x => x.CaseId == caseId);
            db.Entry(grant).Property(x => x.ExpiresUtc).CurrentValue = DateTime.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync();
        });
        using var expired = factory.CreateClient();
        expired.DefaultRequestHeaders.Add("X-Support-Case-Access", original);
        Assert.Equal(HttpStatusCode.NotFound, (await expired.GetAsync("api/public/support/case")).StatusCode);
        var replacement = await Issue();
        using var renewed = factory.CreateClient();
        renewed.DefaultRequestHeaders.Add("X-Support-Case-Access", replacement);
        (await renewed.GetAsync("api/public/support/case")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await expired.GetAsync("api/public/support/case")).StatusCode);
    }

    private Task SeedCase() => factory.SeedAsync(db =>
    {
        db.Companies.AddRange(new Company(company, "Example support"), new Company(foreign, "Other tenant"));
        db.Users.Add(new User(actor, "operator@example.test", "Operator", "dev-header", "support-portal-operator"));
        var c = new SupportCase(caseId, company, "CASE-PORTAL", "Invoice question", null, "Email");
        c.SetStatus(SupportCaseStatuses.Resolved);
        db.SupportCases.Add(c);
        db.SupportMessages.AddRange(
            new SupportMessage(Guid.NewGuid(), company, caseId, SupportMessageDirections.Inbound, "email", Recipient, "support@example.test", "Original message", DateTime.UtcNow),
            new SupportMessage(Guid.NewGuid(), company, caseId, SupportMessageDirections.Internal, "internal", "staff", null, "Secret note", DateTime.UtcNow),
            new SupportMessage(Guid.NewGuid(), company, caseId, SupportMessageDirections.Outbound, "email", "support", "other@example.test", "Another person's message", DateTime.UtcNow));
        return Task.CompletedTask;
    });

    private async Task<string> Issue()
    {
        string? receipt = null;
        await factory.ExecuteScopeAsync(async scope =>
        {
            scope.ServiceProvider.GetRequiredService<IConfiguration>()["SupportCustomerPortal:WebOrigin"] = "https://support.example.test";
            scope.ServiceProvider.GetRequiredService<ICompanyContextAccessor>().SetCompanyId(company);
            var portal = scope.ServiceProvider.GetRequiredService<ISupportCustomerPortal>();
            Assert.Null(await portal.ReceiptAsync(company, caseId, "other@example.test", "sv-SE", default));
            receipt = await portal.ReceiptAsync(company, caseId, Recipient, "sv-SE", default);
            await portal.RecordDeliveryAsync(company, caseId, default);
            await scope.ServiceProvider.GetRequiredService<VirtualCompanyDbContext>().SaveChangesAsync();
        });
        Assert.StartsWith("Följ ditt ärende", receipt);
        return new Uri(receipt!.Split('\n')[1]).Fragment.TrimStart('#');
    }

    public void Dispose() => factory.Dispose();
}
