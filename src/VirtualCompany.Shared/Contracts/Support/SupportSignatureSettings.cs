namespace VirtualCompany.Shared.Contracts.Support;

public sealed record SupportSignatureSettings(string? Signature);
public sealed record UpdateSupportSignature(string? Signature, string? PreviousSignature);
