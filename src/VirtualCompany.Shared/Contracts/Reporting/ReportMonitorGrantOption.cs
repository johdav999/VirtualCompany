namespace VirtualCompany.Shared.Reporting;

public sealed record ReportMonitorGrantOption(Guid Id, string Label, int EvidenceFreshnessMinutes, DateTime? ExpiresUtc);
