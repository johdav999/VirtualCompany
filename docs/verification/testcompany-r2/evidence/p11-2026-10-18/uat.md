# P11 current browser review — 2026-10-18

Product profile, source/build identity, launch and provider mode are in [verification.md](verification.md). This run uses fresh disposable companies and the current Web/API, not a prior binary checkpoint. Only the reset company created through the working fresh-company alternative is destructively confirmed.

| Flow | Expected and observed | Evidence / result |
|---|---|---|
| F01 discoverability | Owner Settings entry opens company-scoped activity/reset; member is denied private panels | Passed: `settingsEntry`, `foreignRefused`, `p11-foreign.png` |
| F02 bounded activity | Retained native draft inputs create a paused schedule, update before first occurrence, start, generate native work and pause future reservations while preserving history | Passed: `p11-active-desktop.png`, `p11-paused-history.png`; final schedule is paused, cadence two days, finite limits 3 occurrences/5 records per occurrence/10 per local day; native run link was followed |
| F03 blocked preview and alternative | Genuine disabled accounting dependency refuses reset and exposes actual fresh-company creation | Passed: `p11-blocked-fresh.png`; fresh company is populated and becomes the supported reset target |
| F04 deliberate/stale confirmation | Read-only preview creates no operation. Save current preview; focus moves to unchecked acknowledgement; changed policy makes its fingerprint stale and refuses without creating a reset | Passed: `stalePreviewRefused`, `p11-deliberate-confirmation.png`; acknowledgement is required before confirmation |
| F05 interrupted recovery and history | One dropped confirmation acknowledgement and a controlled document-write failure retain the same operation/fingerprint. Reload/replay completes its six stages and preserves old baseline/audit history | Passed: `p11-interrupted-reloaded.png`, `p11-reset-complete.png`, native `acceptance-state.json`; exactly one operation advances generation 0 to 1, from four committed stages to six |
| F06 presentation and authority | Desktop 1440×1000, mobile 390×844, English/Swedish, confirmation keyboard focus and no horizontal overflow | Passed and final captures visually inspected: `p11-mobile-swedish.png`, `p11-mobile-fields.png`, owner/member role hosts and foreign refusal |
| F07 late-refusal isolation | After company change, late validation/conflict must not clear the current company's saved schedule/reset request; exact current request can still replay and acknowledge | Passed using the controlled rendered-component substitute: all four before failures and final passing assertions retained. This is not claimed as injected browser network timing |

| Issue | Severity / owner | Acceptance and status |
|---|---|---|
| P11-06 | P1 / schedule/reset error paths | Verified. Cancellation filters prevent old refusals from clearing new company recovery storage; exact current replay, correct scope and acknowledgement cleanup pass |
| P11-H01 | Capture harness / readiness and scrolling | Resolved. Initial finalisation captured a static-to-interactive transition and its old element detached. The first readiness adjustment incorrectly assumed that another reset must currently be supported; a live outbox claim correctly blocked it. Final capture waits for the retained completed operation, settles layout, and uses instant scrolling so long dependency lists do not appear mid-scroll. `capture-initial-failure.log` and `capture-readiness-assumption.log` preserve those attempts. Only native reads and captures were repeated; no reset or schedule action was repeated |

Final activity company `41c83eef-cb24-4399-b181-46f92f895916` retains paused schedule `44ef45e3-a400-484f-8de4-e06b48035dbf` and generated run `1d38cdc1-0d6e-497c-9868-e77338a8b66e`. Provider-blocked company `c026aef2-2514-4178-a484-576e0a8a1dc6` created fresh reset company `c6b83bb0-f204-4092-b72f-6e09ada9f7c1` through the actual alternative.

Reset `6d87d660-d87e-4f27-a91e-956d08a48437` progressed from four to six committed stages with exactly one identity and generation advance. Original baseline `a2839b68-abfd-4203-86da-45a9f91d2ac9` remains retained with retired record availability. The completed reset is shown independently from the next preview's current `outbox_claim_must_drain` blocker; no unsupported-reset override or automatic schedule restart was introduced.

All browser flow flags pass and final read-only exports were reread from the current API. No browser page-error log was produced. Source/build hashes are recorded and all three owned host trees were stopped; their ports no longer listen (`cleanup.json`). No shared company/database/provider connection or unrelated process was reset or stopped.

External-provider/receipt acceptance and P12 integrated release acceptance remain separate gates. The disposable clock advance exercises the actual schedule processor; it is not a product clock override or a live-service acceptance result.
