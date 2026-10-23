# R2-P02 — immutable templates and fresh population

Date: 2026-10-14. Scope: P02 backend only. Implemented and locally verified. P09 UI and P08 reset coordination remain their separate prompts.

## Selectable contracts

Owner-authorised, read-only `GET /api/test-companies/{companyId}/templates` returns Shared `TestCompanyTemplateDto[]`. Each entry contains `Identity(Key, Version, DefinitionHash)`, `TemplateVersion`, name/description, signed 32-bit seed bounds, inclusive business dates 2000-01-01 through 2100-12-31, maximum 366-day window, opening cash, exact sizes, starting-data descriptions and implemented R1 scenario prerequisites. No unavailable later scenario is advertised as executable. Customer issue/send readiness remains on the normal setup/approval endpoints.

Existing `POST .../populate` and `POST .../fresh-companies` accept the same request constructors and routes. Select `TemplateVersion` explicitly. Both result DTOs add nullable `DefinitionHash` and numeric `ExecutionGeneration` without changing positional constructors. Catalogue `ScenarioDefaults` supplies one normal supplier invoice, one customer invoice stopping at `draft`, the selected template payment term and an explicit business-date basis; callers must still select valid owning customer/tax/mailbox inputs. R1's default remains `fictional-services/1`.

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

| Check | Result | Evidence |
|---|---|---|
| Final template/population/fresh/generation and architecture/wire regressions | 38 passed | [TRX](evidence/p02/p02-final-regression.trx) |
| Finance immutable-template invariants, including all int32 seed extremes | 4 passed | [TRX](evidence/p02/p02-finance.trx) |
| Web/API wire composition, including Web build | 1 passed | [TRX](evidence/p02/p02-wire.trx) |
| Combined API/test build | Passed, zero errors | [Build log](evidence/p02/combined-build.log) |
| EF pending model changes on the combined checkpoint | None | [Model check](evidence/p02/model-check.log) |
| SQL R1 upgrade, concurrent claims, restart and fresh recovery | 5 passed | [TRX](evidence/p02/p02-sql-final.trx) |

[Commands](evidence/p02/commands.md) document isolation, failed preliminary attempts and the Windows SQL authentication boundary. [Checkpoint metadata](evidence/p02/checkpoint.json) and the [source manifest](evidence/p02/source-manifest.txt) identify the tested uncommitted source. The base commit alone does not contain R1/P01/P02. The final combined schema checkpoint includes P02, P06, P04 and P05 through `20261014065949_AddTestCompanyAccountingR2P05`; SQL upgrades and EF model parity passed against that combined history. These checks do not claim functional acceptance of the other lanes.

There are **48 distinct passing tests** across the four final suites (38 API/architecture, 4 Finance, 1 Web/wire, 5 SQL). The 33-test earlier composed run is a subset, not an additional count. The full 4,626-file verification manifest has SHA-256 `89750c9d9cbc794dddc021271bf865d5970e1c8e241741d0b1c64917cf5e893d`. All 20 P02-owned source/test/migration files match the main checkout byte-for-byte; their paths and hashes are in [p02-owned-source.txt](evidence/p02/p02-owned-source.txt). Shared integration edits are the Operations module registrations and the EF model snapshot. Scoped whitespace checks passed; unrelated preexisting artifact-directory whitespace is outside this lane.

Local fixtures and controlled transports only. P09 owns browser template controls; no browser acceptance is claimed here. R1 live receipt gates remain separate and blocked; P02 needs no live mailbox/bank credentials.
