# R2-P11 — bounded activity and deliberate reset

Date: 2026-10-14. Existing dirty `main` checkout, base `198bb02d0e381fb3328f9b23abcf7fbe0697872d`. P01–P10 and unrelated changes are preserved. P12 remains the integrated release gate.

## Delivered surface

### Current-checkout completion — 2026-10-18

P11 is reverified against the current combined checkout. A remaining cancellation defect (P11-06) was reproduced and repaired: late HTTP 400/409 refusals from a previous company could clear the newly selected company's schedule/reset recovery storage. Both owning error paths now require the original token to remain current before clearing saved commands. Four new regressions fail before and pass after the repair, retaining exact current-company replay and acknowledgement cleanup.

All **1,239 Web tests**, **37 schedule/reset/mailbox backend checks** and the **current activity/reset wire test** pass. API/UAT build passes with zero warnings/errors; Web compiles through the focused tests. Fresh current-API Chrome flows pass Settings discovery, bounded create/edit/start/generated-run/pause, genuine blocked-reset fresh alternative, deliberate stale-preview refusal, interrupted/lost-acknowledgement reload and one-operation recovery, preserved history, English/Swedish desktop/mobile and foreign refusal. The [dated verification packet](evidence/p11-2026-10-18/verification.md) and [UAT ledger](evidence/p11-2026-10-18/uat.md) retain exact build identities, capture-only harness corrections, native results and completed host cleanup. No schema, parent, P10 Finance or provider implementation was changed. P12 remains the integrated release gate.

### Original delivery

Settings exposes `/settings/test-company/activity?companyId=…` only for an active owner of a persistent test company. `TestCompanyActivity` mounts the owning `TestCompanySchedules` and `TestCompanyResetControls`; any panel access loss removes both panels and clears only the actor/company recovery scope. Scope changes cancel obsolete requests and reset private state. P09's parent and P10's Finance page are unchanged. P12 can link the completed activity route from main controls; the Settings entry is already mounted.

Schedules consume the actual P06 capability identities, versions and hashes. Owners select retained supplier/customer/receipt inputs and inspect their original values, dates, account/connection mappings and limits. Creating a schedule saves it paused; start, pause, update-before-first-occurrence and failed-occurrence recovery use their existing backend actions. Company timezone/local cadence, explicit UTC window, occurrence/per-run/local-day bounds, next due time, reserved count, attempts, lease expiry and generated native run links are visible. Pause does not recall running work or accepted mail. Cancellation applies only to reserved undispatched occurrences. Backend current generation, input readiness, definitions, owner, approval and budgets remain authoritative. Receipt execution uses the backend's current UTC business date; original receipt date remains labelled as reference.

Reset first reads the P08 preview without mutation: pinned template/baseline/generation, every participant's managed/preserved records/documents, dependency blockers and irreversible external history. A supported preview must be saved before its labelled destructive checkbox and confirmation form are shown. Confirmation sends that exact preview ID/fingerprint with explicit acknowledgement. Keyboard focus moves to the checkbox; cancellation only dismisses the unsubmitted confirmation. Refresh discards unsent acknowledgement. A stale/unsupported response requires a newly saved preview, with no deletion override.

Uncertain schedule commands retain the original Shared payload and request key or expected version. Uncertain reset confirmation retains the same preview/fingerprint; replay recovers its existing reset identity. Operation recovery retains the exact operation ID. All snapshots are actor/company-scoped in session storage. No new destructive operation is silently created. Stage progress shows six real committed checkpoints, safe failures, execution leases/reconciliation, initiating-owner recovery and ordinary run/audit destinations. Completion explicitly keeps old schedule history paused and old mailbox reads retired. Unsupported reset embeds the existing working fresh-company workflow with separate connections/setup; it does not delete provider history.

`TestCompanyApiClient.Activity.cs` calls the completed authenticated schedule/reset routes through the common company/correlation transport and existing problem mapping. Shared DTOs remain the only wire definitions. Owning en/sv resources cover the page, inputs, confirmation, recovery and state explanations. No production registration, schema, migration, worker, reset participant, approval or provider contract changed.

## Reference and browser findings

The [written prompt](../../design/references/test-company-r2-activity-reference-prompt.md) preceded built-in ImageGen generation of the [activity/reset reference](../../design/references/test-company-r2-activity-reference.png). Implementation follows the existing shell, pale workspace, white rounded panels, two-column responsive forms, wrapping retained evidence and restrained destructive region. The reference's illustrative limits, cadence and provider readiness do not override actual backend capabilities. In particular, releasing a reset fence never resumes retained schedules automatically.

Chrome found a literal timezone binding and a missing recovery value failing .NET JavaScript conversion to a nullable GUID. The timezone now binds the actual context value. Recovery reads reference snapshots; each activity component owns a separate interop store handle. Storage errors stop render retries and require explicit refresh. The exact failure trace is retained in `evidence/p11/browser/storage-diagnostic-host.log`; a focused failure/refresh regression and real browser rerun verify the repair. Execution blockers are described independently from reset ownership, so an ordinary active lease is not labelled an existing reset.

## Verification

| Scope | Result | Evidence |
|---|---|---|
| Final full Web suite | 1,200 passed, no skips | `evidence/p11/p11-web-accepted-final.trx` |
| Full Web/API wire suite | 1,177 passed, no skips | `evidence/p11/p11-wire-full.trx` |
| P06/P08 schedule/reset/mailbox regression | 36 passed, no skips | `evidence/p11/p11-backend.trx` |
| Owning UI checks | 9 cases included in full Web count | Confirmation/fingerprint, stale refusal, loss/scope replay, unsupported fresh alternative, stages/recovery, typed bounds, permission cleanup, localisation, storage failure/refresh |
| Owning real-client composition | Included in full wire count | Persisted schedule create/replay/update/start/pause/version conflict, unconfirmed refusal, exact reset replay/recovery, retained baseline/schedule history and foreign read/write refusal |
| Web/API/UAT compilation | Passed | Web test build and `uat-build-final.log` |

**2,413 distinct passing tests**; focused and preliminary runs are not counted again. The wire/backend suites precede final presentation/storage fixes; final Web and browser verification cover those fixes. No schema/provider-specific implementation changed, so prior P06/P08 SQL evidence remains their owning acceptance and is not presented as a new P11 SQL run.

The [UAT ledger](evidence/p11/uat.md) is the browser acceptance authority. `scripts/start-testcompany-r2-p11-uat.ps1` launches the disposable real API and separate owner/member Web hosts; `scripts/testcompany-r2-p11-uat.cjs` exercises the page. Runtime identities, state, screenshots, logs and cleanup live in `evidence/p11/browser`; source/build hashes are recorded in `evidence/p11/checkpoint.json`.

Only disposable companies created for this acceptance are confirmed/reset. Native baseline population and draft work use real APIs/services; schedule processing uses the real processor with an explicit two-minute disposable clock advance. A disabled accounting connection with no credentials supplies a genuine unsupported provider dependency. A controlled document-write failure and one dropped reset acknowledgement exercise retained fencing/stages/reload/recovery. These helpers exist only in the disposable UAT host, guarded by its activity flag; no production endpoint or clock override is added. OCR is disabled. Local checks establish no live send/provider receipt/write, statutory approval or P12 release acceptance.
