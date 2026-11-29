using System.Text.Json.Nodes;
using VirtualCompany.Shared.Contracts.Support;
using VirtualCompany.Application.Companies;

namespace VirtualCompany.Application.Support;

public interface ISupportDiscordConnectionService
{
    Task<SupportDiscordSettings> GetAsync(Guid company, Guid actor, CancellationToken ct);
    Task<SupportDiscordInstallLink> StartInstallationAsync(Guid company, Guid actor, SupportDiscordInstallationRequest? input, CancellationToken ct);
    Task<Guid> CompleteInstallationAsync(string state, string code, string? guild, CancellationToken ct);
    Task<SupportDiscordSettings> RefreshAsync(Guid company, Guid actor, CancellationToken ct);
    Task<SupportDiscordSettings> ConfigureAsync(Guid company, Guid actor, ConfigureSupportDiscordRequest input, CancellationToken ct);
    Task<SupportDiscordSettings> DisconnectAsync(Guid company, Guid actor, int version, CancellationToken ct);
    string CallbackDestination(Guid? company, bool success);
}
public interface ISupportDiscordInteractions
{
    bool Verify(ReadOnlySpan<byte> body, string signature, string timestamp);
    Task<JsonObject> ReceiveAsync(JsonObject interaction, CancellationToken ct);
}
public interface ISupportDiscordProcessor
{
    Task ProcessAsync(CancellationToken ct);
    Task ReceiveGatewayAsync(string eventName, JsonObject payload, CancellationToken ct);
    Task<SupportDiscordTicketDto?> GetTicketAsync(Guid company, Guid supportCase, CancellationToken ct);
    Task<SupportDiscordTicketDto?> RecoverAsync(Guid company, Guid actor, Guid supportCase, CancellationToken ct);
}
public interface ISupportDiscordReplySender
{
    Task<SupportDiscordSendResult> SendAsync(SupportReplyDeliveryRequestedMessage message, string body, CancellationToken ct);
    Task ReconcileAsync(Guid company, Guid supportCase, Guid actor, CancellationToken ct);
}
public sealed record SupportDiscordSendResult(string MessageId, string ChannelId, string Recipient);
public sealed class SupportDiscordException(string code, string message, bool retryable = false, bool ambiguous = false,
    DiscordPermissionIssue? permissionIssue = null) : Exception(message)
{
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
    public bool Ambiguous { get; } = ambiguous;
    public DiscordPermissionIssue? PermissionIssue { get; } = permissionIssue;
}
