namespace VirtualCompany.Application.Finance;

public interface ISpirisRejectedTokenHandler
{
    Task<bool> MarkRejectedAccessTokenAsync(Guid companyId, Guid connectionId, string rejectedToken, CancellationToken ct);
}
