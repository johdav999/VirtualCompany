

namespace VirtualCompany.Application.Marketing;

public sealed record MarketingAttributionDto(Guid Id, string SubjectType, Guid SubjectId, string Model,
    string Classification, decimal AttributedValue, string Unit, string EvidenceJson, decimal? Confidence,
    DateTime PeriodStartUtc, DateTime PeriodEndUtc, DateTime CreatedUtc,
    string? OutcomeReference = null, string OutcomeCoverage = "unlinked");

public sealed record MarketingAttributionModelDto(Guid Id,string Name,string ModelType,int Version,string RulesJson,string Limitations,int LookbackDays);

public sealed record MarketingExperimentDecisionDto(Guid Id,Guid ExperimentId,string Decision,int SampleSize,decimal ContaminationRate,bool GuardrailBreached,bool CausalEligible,string EvidenceJson,string Limitations);
