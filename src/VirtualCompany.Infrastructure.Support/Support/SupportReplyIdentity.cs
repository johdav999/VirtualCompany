using System.Globalization;
using System.Resources;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Application.Orchestration;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Support;

internal sealed record SupportReplyIdentity(string Language, string Signature, string Fallback)
{
    private static readonly ResourceManager Text = new(
        "VirtualCompany.Infrastructure.Support.Support.SupportReplyVoice", typeof(SupportReplyIdentity).Assembly);

    public static async Task<SupportReplyIdentity> ResolveAsync(VirtualCompanyDbContext db, SupportCase record,
        Guid? agentId, CancellationToken cancellationToken)
    {
        var company = await db.Companies.AsNoTracking().Where(x => x.Id == record.CompanyId)
            .Select(x => new { x.Name, x.Language, x.Settings }).SingleOrDefaultAsync(cancellationToken);
        var recipient = record.ContactId is Guid contactId
            ? await db.Contacts.AsNoTracking().Where(x => x.CompanyId == record.CompanyId && x.Id == contactId && !x.IsDeleted)
                .Select(x => x.PreferredLanguage).SingleOrDefaultAsync(cancellationToken)
            : null;
        var agentName = agentId.HasValue
            ? await db.Agents.AsNoTracking().Where(x => x.CompanyId == record.CompanyId && x.Id == agentId)
                .Select(x => x.DisplayName).SingleOrDefaultAsync(cancellationToken)
            : null;
        var language = CommunicationLanguageResolver.Resolve(recipient, record.ConversationLanguage, null, company?.Language).LanguageTag;
        // Use the supported translation for regional variants such as fr-CA.
        var culture = CultureInfo.GetCultureInfo(language.Split('-')[0].ToLowerInvariant() switch
        {
            "sv" => "sv-SE", "es" => "es-ES", "fr" => "fr-FR", _ => "en-GB"
        });
        string Copy(string key) => Text.GetString(key, culture)!;
        var team = company is null ? Copy("Team") : string.Format(culture, Copy("TeamAtCompany"), company.Name);
        var signature = SupportSignatureSettingsService.ReadSignature(company?.Settings) ??
            string.Join("\n", new[] { agentName, team }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return new(language, signature, $"{Copy("Fallback")}\n\n{Copy("Closing")}\n{signature}");
    }
}
