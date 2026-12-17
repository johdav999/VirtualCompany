using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VirtualCompany.Api.Tests;
using VirtualCompany.Application.Auth;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

internal static class SupportCustomerUatFixture
{
    // Browser verification uses disposable SQLite, the composed API, and a captured outbound receipt.
    public static async Task<object> SeedAsync(SupportDiscordFixture factory)
    {
        var company = SupportDiscordFixture.Company;
        var id = Guid.NewGuid();
        var customer = "accounts@riverside.example";
        string? receipt = null, expiredReceipt = null;
        await factory.ExecuteScopeAsync(async scope =>
        {
            var services = scope.ServiceProvider;
            services.GetRequiredService<IConfiguration>()["SupportCustomerPortal:WebOrigin"] = "http://localhost:5542";
            services.GetRequiredService<ICompanyContextAccessor>().SetCompanyId(company);
            var db = services.GetRequiredService<VirtualCompanyDbContext>();
            var now = DateTime.UtcNow;
            (await db.Companies.SingleAsync(x => x.Id == company)).Rename("Nordholm Services");
            var c = new SupportCase(id, company, "SUP-20261201-0001", "Unable to download my invoice", "Download fails when I open this month’s invoice.", "Email", createdUtc: now.AddHours(-2));
            var riverside = new CustomerCompany(Guid.NewGuid(), company, "Riverside Studio");
            var contact = new Contact(Guid.NewGuid(), company, "Alex Morgan", customer, riverside.Id);
            db.AddRange(riverside, contact);
            c.LinkContext(contact.Id, riverside.Id, null, null);
            c.Assign(null, SupportDiscordFixture.Owner);
            c.MarkCustomerMessage(now.AddHours(-2)); c.MarkFirstResponseSent(now.AddHours(-1));
            c.SetStatus(SupportCaseStatuses.Resolved);
            c.Messages.Add(new(Guid.NewGuid(), company, id, SupportMessageDirections.Inbound, "email", customer, "help@nordholm.example", "The download button shows an error when I open the invoice. Can you help?", now.AddHours(-2)));
            c.Messages.Add(new(Guid.NewGuid(), company, id, SupportMessageDirections.Outbound, "email", "support", customer, "We’ve restored your download. Please open Billing and choose Download PDF. If the problem continues, send us a message here.", now.AddHours(-1)));
            db.Add(c);
            var next = new SupportCase(Guid.NewGuid(), company, "SUP-20261201-0002", "Update the billing contact", "A new finance lead needs invoice copies.", "Email");
            var brightfield = new CustomerCompany(Guid.NewGuid(), company, "Brightfield Design");
            db.Add(brightfield);
            next.LinkContext(null, brightfield.Id, null, null);
            next.SetSla(now.AddMinutes(35), now.AddDays(1));
            next.Messages.Add(new(Guid.NewGuid(), company, next.Id, SupportMessageDirections.Inbound, "email", "team@brightfield.example", "help@nordholm.example", next.Description!, now));
            db.Add(next);
            var pending = new SupportCase(Guid.NewGuid(), company, "SUP-20261201-0003", "New sender on an invoice conversation", "Please check which conversation this belongs to.", "Email");
            pending.SetSla(now.AddMinutes(-14), now.AddDays(1));
            pending.Messages.Add(new(Guid.NewGuid(), company, pending.Id, SupportMessageDirections.Inbound, "email", "buyer@oak.example", "help@nordholm.example", "Could you send the invoice again?", now, claimedCaseId: id));
            db.Add(pending);
            await db.SaveChangesAsync();
            var doc = await db.CompanyKnowledgeDocuments.FirstAsync(d => d.CompanyId == company);
            await services.GetRequiredService<ISupportCustomerArticles>().PublishAsync(company, SupportDiscordFixture.Owner,
                new(doc.Id, "Where can I find my account details?", "Open your account profile. If you still need help, reply to your support case."), default);
            var portal = services.GetRequiredService<ISupportCustomerPortal>();
            receipt = await portal.ReceiptAsync(company, id, customer, "en-GB", default);
            await portal.RecordDeliveryAsync(company, id, default);
            await db.SaveChangesAsync();
            var expiredCase = new SupportCase(Guid.NewGuid(), company, "SUP-20261201-0004", "Archived billing question", null, "Email");
            expiredCase.SetStatus(SupportCaseStatuses.Closed);
            expiredCase.Messages.Add(new(Guid.NewGuid(), company, expiredCase.Id, SupportMessageDirections.Inbound, "email",
                customer, "help@nordholm.example", "Previous invoice question", now.AddDays(-40)));
            db.Add(expiredCase);
            await db.SaveChangesAsync();
            expiredReceipt = await portal.ReceiptAsync(company, expiredCase.Id, customer, "en-GB", default);
            var expiredAccess = await db.Set<SupportCustomerAccess>().SingleAsync(x => x.CaseId == expiredCase.Id);
            db.Entry(expiredAccess).Property(x => x.ExpiresUtc).CurrentValue = now.AddDays(-1);
            await db.SaveChangesAsync();
        });
        return new { company, caseId = id, receipt = receipt!.Split('\n')[1], expiredReceipt = expiredReceipt!.Split('\n')[1] };
    }
}
