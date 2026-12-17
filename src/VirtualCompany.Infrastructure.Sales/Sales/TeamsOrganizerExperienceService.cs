using Microsoft.EntityFrameworkCore;
using VirtualCompany.Infrastructure.Sales.Sales;
using VirtualCompany.Application.Sales;
using VirtualCompany.Domain.Entities;
using VirtualCompany.Domain.Enums;
using VirtualCompany.Infrastructure.Persistence;

namespace VirtualCompany.Infrastructure.Sales;

internal sealed class TeamsOrganizerExperienceService(
    VirtualCompanyDbContext db,
    ITeamsPresenterReadinessService readinessService,
    ITeamsPresenterRolloutPolicy rolloutPolicy) : ITeamsOrganizerExperienceService
{
    public async Task<TeamsOrganizerPresenterStateDto> GetAsync(Guid companyId, Guid actorUserId,
        Guid meetingSessionId, Guid? requestEntraTenantId, CancellationToken ct)
    {
        if (!await db.CompanyMemberships.AsNoTracking().AnyAsync(member => member.CompanyId == companyId &&
                member.UserId == actorUserId && member.Status == CompanyMembershipStatus.Active, ct))
            throw new UnauthorizedAccessException("An active company membership is required.");

        var meeting = await db.SalesMeetingSessions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == companyId && item.Id == meetingSessionId, ct)
            ?? throw new KeyNotFoundException("The sales meeting session was not found.");
        var invitation = await db.SalesMeetingInvitations.AsNoTracking()
            .SingleAsync(item => item.CompanyId == companyId && item.Id == meeting.InvitationId, ct);
        var call = await db.TeamsMeetingCalls.AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == companyId && item.MeetingSessionId == meetingSessionId, ct);
        var registration = await db.TeamsTenantRegistrations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.CompanyId == companyId, ct);
        var rollout = await rolloutPolicy.EvaluateAsync(companyId, actorUserId, requestEntraTenantId, ct, meetingSessionId);
        var readiness = await readinessService.GetReadinessAsync(companyId, ct);
        // Company-wide readiness intentionally cannot authorize a first test. Apply the
        // meeting-scoped rollout decision only to this authorized organizer's response.
        readiness = readiness with
        {
            Rollout = rollout,
            LiveCallingReady = rollout.Allowed && readiness.EffectiveCapabilities.CallControl &&
                (!readiness.ConfiguredCapabilities.Audio || readiness.EffectiveCapabilities.Audio),
            Checks = readiness.Checks.Select(c => c.Name == TeamsPresenterReadinessCheckNames.Rollout
                ? c with { Ready = rollout.Allowed, State = rollout.Allowed ? "ready" : "blocked", ReasonCode = rollout.ReasonCode, Message = rollout.Message } : c).ToArray()
        };
        var isOrganizer = meeting.CreatedByUserId == actorUserId && invitation.CreatedByUserId == actorUserId;
        var guidance = Guidance(call, rollout, registration, isOrganizer);

        return new TeamsOrganizerPresenterStateDto(
            companyId, meetingSessionId, isOrganizer,
            meeting.ConsentStatus.ToStorageValue(), meeting.ConsentRecordedUtc, meeting.RetentionUntilUtc,
            meeting.PresentationControlMode, meeting.PresentationControlUpdatedByUserId,
            meeting.PresentationControlUpdatedUtc, invitation.OnlineMeetingUrl,
            call is null ? null : TeamsCallControlService.Map(call), readiness, rollout, guidance,
            TeamsOrganizerText.Get("AttendeeDisclosure"),
            TeamsOrganizerText.Get("ConsentDisclosure"));
    }

    private static TeamsOrganizerGuidanceDto Guidance(TeamsMeetingCall? call,
        TeamsPresenterRolloutDto rollout, TeamsTenantRegistration? registration, bool isOrganizer)
    {
        if (!isOrganizer) return new("organizer_required", TeamsOrganizerText.Get("OrganizerRequired"),
            TeamsOrganizerText.Get("OrganizerActions"), [], false);
        if (!rollout.Allowed) return new(rollout.ReasonCode, TeamsOrganizerText.Get("NotReady"),
            rollout.Message, [TeamsOrganizerText.Get("UseTypedControls")], false);
        if (registration is null) return new("tenant_registration_missing", TeamsOrganizerText.Get("ConnectTenant"),
            TeamsOrganizerText.Get("ApproveTenant"), [], false);
        if (call is null) return new("request_join", TeamsOrganizerText.Get("Invite"),
            TeamsOrganizerText.Get("LobbyPolicy"),
            [TeamsOrganizerText.Get("RequestJoin"), TeamsOrganizerText.Get("WaitForProvider")], false);
        if (call.State == TeamsMeetingCallStates.WaitingInLobby) return new("native_admission_required", TeamsOrganizerText.Get("Admit"),
            TeamsOrganizerText.Get("ManualAdmission"),
            [TeamsOrganizerText.Get("OpenPeople"), TeamsOrganizerText.Get("FindBot"), TeamsOrganizerText.Get("WaitUntilConnected")], true);
        if (call.State == TeamsMeetingCallStates.Connected && !call.MediaStartAuthorizedUtc.HasValue)
            return new("audio_authorization_required", TeamsOrganizerText.Get("StartWhenReady"),
                TeamsOrganizerText.Get("ExplicitStart"),
                [TeamsOrganizerText.Get("ConfirmConsent"), TeamsOrganizerText.Get("InformAttendees"), TeamsOrganizerText.Get("StartAudio")], false);
        if (call.State == TeamsMeetingCallStates.ReconciliationRequired)
            return new("reconciliation_required", TeamsOrganizerText.Get("ConfirmState"),
                TeamsOrganizerText.Get("UncertainOutcome"),
                [TeamsOrganizerText.Get("SelectReconcile"), TeamsOrganizerText.Get("StillUncertain")], true);
        return new("native_stage_control", TeamsOrganizerText.Get("UseControls"),
            TeamsOrganizerText.Get("ShareFromPanel"),
            [TeamsOrganizerText.Get("SelectShare"), TeamsOrganizerText.Get("SharingBlocked"), TeamsOrganizerText.Get("EndShare")], true);
    }
}
