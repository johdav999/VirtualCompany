using VirtualCompany.Shared.Reporting;

namespace VirtualCompany.Application.Reporting;

public interface IReportMonitorGrantReader
{
    Task<IReadOnlyList<ReportMonitorGrantOption>> ListAsync(Guid companyId, CancellationToken cancellationToken);
}
