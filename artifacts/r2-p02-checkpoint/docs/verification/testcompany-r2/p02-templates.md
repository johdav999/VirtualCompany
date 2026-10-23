# R2-P02 — immutable templates and fresh population

Date: 2026-10-14. Scope: P02 backend only. Implementation present; verification in progress.

## Selectable contracts

Owner-authorised, read-only `GET /api/test-companies/{companyId}/templates` returns Shared `TestCompanyTemplateDto[]`. Each entry contains `Identity(Key, Version, DefinitionHash)`, `TemplateVersion`, name/description, signed 32-bit seed bounds, inclusive business dates 2000-01-01 through 2100-12-31, maximum 366-day window, opening cash, exact sizes, starting-data descriptions and implemented R1 scenario prerequisites. No unavailable later scenario is advertised as executable. Customer issue/send readiness remains on the normal setup/approval endpoints.

Existing `POST .../populate` and `POST .../fresh-companies` accept the same request constructors and routes. Select `TemplateVersion` explicitly. Both result DTOs add nullable `DefinitionHash` and numeric `ExecutionGeneration` without changing positional constructors. R1's default remains `fictional-services/1`.

| Version | Small customers/suppliers/products/history | Medium | Large | Opening cash | Terms |
|---|---|---|---|---|---|
| `fictional-services/1` | 2/2/3/5 | 5/3/5/20 | 10/5/8/50 | 42,000 | 30 days |
| `fictional-workshop/1` | 3/2/4/8 | 8/4/6/24 | 16/6/10/60 | 18,000 | 14 days |

Each history count produces that many unpaid draft invoices, unpaid draft bills and independent cash transactions. Opening equity offsets cash. Closing balances include earlier cash activity through the chosen closing date. The workshop uses household customers, parts suppliers and repair packages priced 250–999 in the company currency; services retain their original 100–1,999 price algorithm. No inventory valuation, statutory readiness, extraction, issued invoices or settlement is asserted. Both retain incomplete neutral accounting setup and fictional, unverified identities.

Application `ITestCompanyTemplateRegistry` resolves immutable definitions and normalises supported input. Operations `ITestCompanyPopulationExecutorRegistry.Resolve(templateVersion)` returns the matching P01 typed `ITestCompanyScenarioExecutor<PopulateTestCompanyRequest, TestCompanyRunDto>`; fresh provisioning uses it. Finance fixtures consume the resolved recipe through their existing contract. Definition changes require a new version, not alteration of a published recipe/hash.

Runs persist a definition hash and reject mismatched executors on execution/recovery. The persisted product-catalogue document includes version/hash/generation/run provenance. Identical inputs reproduce monetary values, dates and business document numbers; company/template/generation qualify physical record IDs. `fictional-services/1` generation-zero IDs, catalogue bytes, counts, prices and request fingerprints retain R1 semantics. Run uniqueness and baseline uniqueness now include execution generation; retained runs stay readable across generations. Additional history requires the same pinned baseline, seed, size, currency, unmodified chart/openings, open periods and a strictly later date window.

## P08 restoration boundary

Operations registers one `ITestCompanyResetParticipant` with key `template_population`. Preview reads baseline provenance without changing business state. It describes this participant's scope only; Finance/mailbox/provider dependency eligibility and deletion belong to their owners. It preserves run/step/audit evidence.

`QuiesceAsync` requires an owned persisted `reset` run, the source generation fenced by P01, and complete population. `RestoreAsync`/`RecoverAsync` accept only stage `template_restore` and the authenticated initiating owner. Before calling them, P08 must:

1. Establish full participant eligibility and safely remove managed data through owning participants.
2. Persist a current-generation `TestCompanyRun` of kind `reset`, status `running` or `waiting`, with the selected retained baseline's template version and definition hash.
3. Complete coordinator steps `eligibility` and `remove_managed_data` on that reset. Its `template_restore` step must retain a `population_run` record pointing to the completed baseline in the immediately previous generation.
4. Establish the authorised new active generation while retaining P08's reset exclusion. This participant cannot advance a generation or release a fence.

Restoration verifies the grant, selects the pinned original parameters, uses stable key `reset-populate:{resetId:N}`, and executes all four ordinary population steps. Recovery returns to that same run and skips completed steps. It never deletes state and exposes no reset API. The normal baseline validation still refuses undeleted Finance setup. P08 remains responsible for all-generation exclusion while the new generation is restored and for detecting unknown dependencies before deletion.

## Migration ownership

Generated `20261014063043_AddTestCompanyTemplateDefinitionsR2P02` adds the nullable definition hash, backfills retained R1 population/fresh runs with the preserved definition hash, and replaces two unique indexes with generation-qualified equivalents. Existing migration IDs and records are retained. It contains only P02 schema operations. Other lanes were changing their models concurrently; their unfinished bank/accounting/schedule tables were explicitly excluded from this migration/designer/snapshot and remain their integration responsibility.

Operations registrations own catalogue, registry, both population scenario adapters, executor resolution and restoration. Shared/Application/Domain/Finance/Persistence/API are changed; no P03 supplier generator, P06 scheduler or P09 UI implementation is included.

## Evidence

Pending focused template invariants, composed API/population/fresh/restoration tests, SQL upgrade/concurrent recovery, wire/build checks and source checkpoint. Local fixtures and controlled transports only. P09 owns browser template controls; no browser acceptance is claimed here. R1 live receipt gates remain separate and blocked; P02 needs no live mailbox/bank credentials.
