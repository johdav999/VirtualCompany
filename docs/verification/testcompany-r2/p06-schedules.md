# R2-P06 — bounded activity schedules

Date: 2026-10-14. Scope: prompt 6. Implemented and locally verified: 61 distinct selected tests passed, including SQL Server upgrade/concurrency/recovery. API/Web builds and the combined EF model check passed.

## Runtime and ownership

Operations owns `ITestCompanyScheduleService`, `ITestCompanyScheduleProcessor`, one `TestCompanyScheduleWorker`, schedule/occurrence persistence, and the `test_company_schedules` reset participant. The worker polls every 30 seconds using `TimeProvider` and processes at most 50 companies per tick, oldest work first. Each company has at most ten schedules per generation. It uses the existing P01 execution boundary and existing scenario commands/outbox; it is not another provider scheduler.

`ITestCompanyScheduledScenario` bridges typed capability inputs to the P01 executor. Operations registers the supplier bridge; Finance registers the customer bridge. Both call the real R1 executor. New scenario lanes supply an owning bridge and a typed Shared input variant; they do not edit the worker. Both the actual executor identity/hash and P01 availability descriptor must match. The scheduler never approves, issues, sends, reconciles or settles a business record itself.

The background actor seam is internal to Operations. `TestCompanyScheduleActorContext` is entered only inside an admitted occurrence lease. `CompanyQueryService.ScheduledActor` verifies company/generation/actor, lease token, tenant context and current owner membership before exposing the stored initiating user to the ordinary R1 commands. HTTP clients cannot set this scope. P01 continues to check expiry, generation, owner and binding at business commit/provider execution. Ordinary identity resolution is unchanged outside this scope.

## Finite limits and time

- Create is paused. Start is explicit. Creation requires a completed population in the current active generation, and pins its template key/version/hash plus the scenario key/version/hash and typed parameter snapshot.
- Cadence is one local wall-clock time every 1–30 days in the company's timezone captured at creation. Changing the company timezone later does not reinterpret retained slots.
- Windows are explicit UTC instants, at most 90 days long, starting no more than five minutes in the past or 90 days ahead. There are at most 90 admitted occurrences, 1–5 records per occurrence, and a configured per-schedule reservation budget of 1–10 records per UTC day. The additional company-wide ceiling is ten reserved records per UTC day across all schedules/generations. Failed/cancelled reservations still consume their budget.
- The UTC budget day is the reservation day, not the scenario's fictional invoice date or provider execution date. Delayed approval/delivery continues under the ordinary business workflow. The scheduler does not advance Finance or provider clocks.
- For spring DST gaps, use the first valid local minute; for autumn folds, use the earlier UTC instant exactly once. UTC due time is the durable occurrence identity. Cadence slots outside the UTC window do not execute.
- On downtime/resume, retain skipped evidence for older due slots and reserve at most the latest due slot per schedule. After the window has ended, all missed slots are skipped. A pending/uncertain previous occurrence prevents overlapping generation from that schedule. Daily/lifetime limits are not refunded or reset by retry, pause or restart.
- Scenario seeds, amounts and business dates remain pinned. Only the command idempotency key is replaced with `schedule:{scheduleId:N}:{generation}:{dueUtc.Ticks}`; company scope also participates in database uniqueness. A retry never gets a new key.

## Pause and recovery

Schedule reservation, start/update/pause, claims and reset quiescence serialize on SQL Server transaction application locks. Lock order is P01 `test-company-generation:{companyId:D}`, then `test-company-schedules:{companyId:D}`. Occurrence uniqueness is enforced on company/schedule/generation/UTC due time. SQL Server is the production concurrency authority; SQLite tests cover only compatible sequential behavior.

Pause immediately prevents new reservations. `CancelReservedOccurrences=true` also cancels occurrences not yet claimed; false explicitly drains those reservations. A claim that wins the race is running and remains visible. Already queued business runs, accepted mail/payments and human approvals are not recalled or cancelled by pause.

Claims last eleven minutes, longer than the P01 ten-minute internal lease. After an interrupted host, an expired claim retries the original key, first looking for an already committed run. At most three automatic claims are attempted; further uncertainty needs the owner recovery command. Known authority/policy refusals are failed; unexpected interruptions are `recovery_required`. Recovery of an existing run is a pure lookup followed by occurrence acknowledgement, not a provider resend. Explicit recovery can drain a failed occurrence while its schedule is paused. Cancelled occurrences remain cancelled.

The occurrence state `dispatched` means a durable ordinary scenario run was created or recovered. `RunStatus` separately shows the actual run state. The retained run route exposes the exact run and ordinary record provenance without a newest-50 list truncation. Audit events preserve reservation/skip, claim/recovery, command and dispatch/failure transitions. Stale claim tokens cannot overwrite a newer claim's outcome.

## API and wire handoff to P11

All routes are below `/api/test-companies/{companyId}/schedules`, require authenticated company membership at transport, and enforce current owner authority in the Application service. Foreign IDs are scoped before lookup. Read routes do not reserve, retry, scan or mutate.

| Method/path | Shared request/result |
|---|---|
| GET root | `IReadOnlyList<TestCompanyScheduleDto>` |
| GET `capabilities` | `IReadOnlyList<TestCompanyScheduleCapabilityDto>` |
| GET `{scheduleId}` | `TestCompanyScheduleDto` |
| POST root | `CreateTestCompanyScheduleRequest(IdempotencyKey, Settings)` |
| PUT `{scheduleId}` | `UpdateTestCompanyScheduleRequest(ExpectedVersion, Settings)` |
| POST `{scheduleId}/start` | `TestCompanyScheduleCommand(ExpectedVersion)` |
| POST `{scheduleId}/pause` | `PauseTestCompanyScheduleRequest(ExpectedVersion, CancelReservedOccurrences)` |
| POST `{scheduleId}/occurrences/{occurrenceId}/recover` | No body; returns the same schedule/occurrence identity |
| GET `{scheduleId}/occurrences/{occurrenceId}/run` | `TestCompanyScheduleRunDto`, exact retained run/provenance |

Settings contain the pinned identity, polymorphic typed input (`kind: supplier_bill` or `customer_invoice` with the existing capability `Parameters`), local first date/time, interval, P01 `TestCompanyExecutionLimits` and daily reservation bound. Updates require a paused schedule with no occurrence history; after history exists, create another finite schedule. Version conflicts are 409; unavailable/missing prerequisites and bounds failures return a reason code in problem details; foreign or non-owner access is 403. Missing scoped records are 404. Capabilities describe registered versions; create/start/execution check actual input readiness again.

## P08 participant handoff

Participant key: `test_company_schedules`. Preview is read-only, fingerprints schedule versions and occurrence/run states, identifies paused managed schedules and preserved occurrence history, and reports running/uncertain occurrences or unfinished generated business runs as drain blockers. Other Finance/mailbox/provider dependencies still belong to their own participants.

`QuiesceAsync(envelope, resetId)` requires current owner authority and a non-empty stable reset ID. It pauses the generation and cancels only unclaimed occurrences. An already quiesced schedule cannot be transferred to another reset. `RestoreAsync` and `RecoverAsync` accept stage `preserve_paused_activity`: preserve history, require completed drain, never delete or auto-start schedules. Recovery of an older generation is allowed only when its schedules were already quiesced by that reset. P08 must call the control-plane participant outside a generation execution lease after fencing; it must drain/reconcile owning business workflows before restoration. No reset HTTP endpoint or destructive operation is added here.

## Schema and verification

Generated and inspected migration: `20261014064954_AddTestCompanySchedulesR2P06`, adding only `test_company_schedules` and `test_company_schedule_occurrences`, their relational limits/identities/claims, indexes and restrictive relationships. It follows P02's template migration. Final combined schema validation also includes `20261014065411_AddSimulatedBankR2P04` and `20261014065949_AddTestCompanyAccountingR2P05`; the shared snapshot preserves all three lanes. EF reports no pending model changes.

| Verification | Result | Evidence |
|---|---|---|
| DST gap/fold, UTC slot uniqueness and finite cadence bounds | 5 passed | [Domain TRX](evidence/p06/p06-domain.trx) |
| Production worker discovery, real supplier/customer commands, pause/cancel/recovery, owner/tenant/policy/approval boundaries, budget and retained runs | 8 passed | [Schedule API TRX](evidence/p06/p06-api-final.trx) |
| SQL Server P01 upgrade with retained ordinary data, four concurrent workers, unique occurrence constraint, restart/lost-ack recovery and pause race | 1 passed | [SQL TRX](evidence/p06/p06-sql.trx) |
| API build through composed test project | Passed | [Final build/test log](evidence/p06/artifacts-r2-p06-regression-final.log) |
| Web build | Passed, zero errors | [Web build log](evidence/p06/artifacts-r2-p06-web.log) |
| Combined EF pending model check | None | [Model check](evidence/p06/artifacts-r2-p06-model.log) |
| Broader supplier/customer/generation/policy/authorization/registration regressions, including the eight schedule tests | 55 passed | [Final regression TRX](evidence/p06/p06-api-regression-final.trx) |

Evidence is stored separately in [evidence/p06](evidence/p06); [commands and schema history](evidence/p06/commands.md) make it reproducible. Earlier diagnostic failures are superseded only by the explicitly named passing packets. Existing compiler/model warnings remain. Local controlled transport is not live mailbox receipt or provider acceptance. R1 G01/G02 remain blocked under the established local-only scope. P11 owns browser/UI acceptance; none is claimed by P06.

Concurrent P02–P05 changes were present during implementation. P06 owns new schedule files, small Operations/Finance registrations, the DbContext sets/filters and the narrowly gated background actor extension. Existing supplier/customer/template executors were not rewritten. Legacy regression expectations were updated for the already integrated R2 payment/accounting refusal codes and explicit live-provider selection; the original denial and zero-provider-access assertions remain. Use the complete working checkout, not the base commit alone, when transferring this lane.

Checkpoint: uncommitted `main`, base `198bb02d0e381fb3328f9b23abcf7fbe0697872d`. The [source manifest](evidence/p06/source-manifest.txt) records 28 P06 implementation/test and shared integration files, including the combined snapshot. Manifest SHA-256: `c568157bdf7d8698a38cc9510075b55e9e8af58dd1c7e4870ec3f145355afaa6`. This identifies the lane's source content; it does not replace the full R1/P01 and concurrently integrated dependency checkpoint.
