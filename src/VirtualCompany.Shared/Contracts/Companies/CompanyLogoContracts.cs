namespace VirtualCompany.Shared.Contracts.Companies;
public sealed record CompanyLogoDto(string? DataUrl, string Checksum);
public sealed record SaveCompanyLogoRequest(string? DataUrl, string ExpectedChecksum);
