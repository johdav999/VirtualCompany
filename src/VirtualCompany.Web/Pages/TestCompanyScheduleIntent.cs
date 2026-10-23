using VirtualCompany.Shared.Contracts.Companies;
namespace VirtualCompany.Web.Pages;

// Presentation-only recovery envelope. Requests remain the authoritative Shared DTOs.
public sealed record TestCompanyScheduleIntent(string Action, Guid? ScheduleId, long ExpectedVersion,
    CreateTestCompanyScheduleRequest? Create = null, TestCompanyScheduleSettings? Settings = null,
    bool CancelReserved = false, Guid? OccurrenceId = null);
