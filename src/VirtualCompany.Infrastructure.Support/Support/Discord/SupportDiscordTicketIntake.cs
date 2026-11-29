using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Support;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

internal sealed class SupportDiscordTicketIntake(VirtualCompanyDbContext db, ISupportCaseService cases, TimeProvider clock)
{
    public Task<int> CountRecentAsync(Guid company, string requester, CancellationToken ct)
    {
        var since = clock.GetUtcNow().UtcDateTime.AddHours(-1);
        return db.SupportDiscordTickets.IgnoreQueryFilters().CountAsync(x => x.CompanyId == company &&
            x.RequesterId == requester && x.CreatedUtc > since, ct);
    }

    // Both intake paths commit the case and pending conversation in their caller's transaction.
    public async Task<SupportCase> CreateAsync(SupportDiscordConnection connection, string id, string requester,
        string subject, string body, DateTime received, string? sourceChannel, CancellationToken ct)
    {
        var company = connection.CompanyId;
        var created = await cases.CreateCaseAsync(company, Guid.Empty, new CreateSupportCaseRequest(subject, body, "Discord"), ct);
        var supportCase = await db.SupportCases.SingleAsync(x => x.Id == created.Id && x.CompanyId == company, ct);
        supportCase.MarkCustomerMessage(received);
        db.SupportDiscordTickets.Add(new(company, connection.Id, created.Id, id, requester, connection.StaffRoleId,
            clock.GetUtcNow().UtcDateTime, sourceChannel));
        db.SupportMessages.Add(new(Guid.NewGuid(), company, created.Id, SupportMessageDirections.Inbound,
            "discord", "discord:" + requester, sourceChannel is null ? "support" : "discord:" + sourceChannel,
            body, received, providerMessageId: (sourceChannel is null ? "discord:interaction:" : "discord:message:") + id));
        await db.SaveChangesAsync(ct);
        return supportCase;
    }
}
