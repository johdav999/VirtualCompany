using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VirtualCompany.Application.Mailbox;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;

namespace VirtualCompany.Application.Companies;

public static class TestCompanyMailboxBinding
{
    public static string Fingerprint(MailboxConnection connection) => Hash(new
    {
        connection.CompanyId, connection.Id, connection.UserId, connection.ExternalAccountConnectionId,
        connection.Provider, connection.Purpose, connection.EmailAddress, connection.MailboxExternalId,
        connection.ProfileKey, connection.AuthenticationType, connection.AuthenticatedUsername,
        connection.ImapHost, connection.ImapPort, connection.ImapTlsMode,
        connection.SmtpHost, connection.SmtpPort, connection.SmtpTlsMode,
        ExternalCompanyId = connection.ExternalAccountConnection?.CompanyId,
        ExternalUserId = connection.ExternalAccountConnection?.UserId,
        ExternalProvider = connection.ExternalAccountConnection?.Provider,
        ExternalEmail = connection.ExternalAccountConnection?.AccountEmail,
        ExternalIdentity = connection.ExternalAccountConnection?.ExternalAccountId,
        CredentialPurpose = connection.ExternalAccountConnection?.CredentialPurposePrefix
    });

    public static string TransportFingerprint(MailboxConnection connection) => Hash(new
    {
        Sender = connection.EmailAddress, Username = connection.AuthenticatedUsername, Authentication = connection.AuthenticationType,
        ImapHost = connection.ImapHost, ImapPort = connection.ImapPort, ImapTls = connection.ImapTlsMode,
        SmtpHost = connection.SmtpHost, SmtpPort = connection.SmtpPort, SmtpTls = connection.SmtpTlsMode
    });

    public static string TransportFingerprint(MailboxTransportContext context) => Hash(new
    {
        Sender = context.EmailAddress, Username = context.Credential.Username, Authentication = (MailboxAuthenticationType?)context.Credential.AuthenticationType,
        ImapHost = context.Settings.Imap.Host, ImapPort = (int?)context.Settings.Imap.Port, ImapTls = (MailboxTlsMode?)context.Settings.Imap.TlsMode,
        SmtpHost = context.Settings.Smtp.Host, SmtpPort = (int?)context.Settings.Smtp.Port, SmtpTls = (MailboxTlsMode?)context.Settings.Smtp.TlsMode
    });

    public static string NormalizeAddress(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || value.Contains('\r') || value.Contains('\n') ||
            !MailAddress.TryCreate(value.Trim(), out var parsed) || !StringComparer.OrdinalIgnoreCase.Equals(parsed.Address, value.Trim()))
            throw new ArgumentException("Use one complete email address without a display name or wildcard.");
        return parsed.Address.ToLowerInvariant();
    }

    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
}
