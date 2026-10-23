# P01 flow verification packet

Product: Virtual Company, ASP.NET Core modular monolith. Environment: disposable composed test hosts with authenticated development-header identities; SQL Server tests use newly named `virtualcompany_testcompany_*` databases. No production data or provider credentials are used.

Scope: backend vertical slice only. P01 does not add a UI surface. This packet follows the installed `polish-uat-loop` workflow using composed HTTP tests as the safe substitute for user-flow checks; SQL tests additionally restart the application host against persisted state.

Roles: eligible creator, active owner, admin, manager, revoked owner, unrelated company owner.

| Flow | Expected behavior | Evidence |
|---|---|---|
| FLOW-001 Create/select/read | Ordinary onboarding persists settings, owner, agents, and identity; another request can select and read the same company. | `TestCompanyProvisioningTests.Creates_normal_company_with_owner_agents_and_protected_identity_and_survives_new_request_scope` |
| FLOW-002 Lost response / conflicting request | Same actor/key returns identical result; changed settings return 409; another actor gets a separate company. | Retry and foreign-profile tests |
| FLOW-003 Partial failure | Failure after onboarding saves rolls back company, owner, agents, selection, and audit; repeating the original request succeeds. | Failure injection test |
| FLOW-004 Owner and tenant boundaries | Admin, manager, revoked owner, and unrelated user cannot inspect private controls or recover another owner's result. | Owner/profile tests |
| FLOW-005 Initial external protection | Provider access never occurs for prohibited email or outbox execution. Blocked work has a stable reason and denied evidence. | Email/outbox/SMTP checks |
| FLOW-006 SQL upgrade and restart | Existing ordinary/demo rows survive; two concurrent requests create one result; another application host rehydrates and recovers it. | `TestCompanySqlServerTests` |

| Finding | Severity | Disposition | Regression |
|---|---|---|---|
| P01-001 Existing sales provisioning marked identity after onboarding save; that ordering is unsuitable for general test provisioning. | P1 | New test onboarding sets identity before any save and wraps the whole operation in one transaction. Legacy sales behavior is preserved. | Creation, rollback, and initial protection tests |
| P01-002 New request annotations initially targeted record properties, which ASP.NET Core rejects. | P1 | Corrected to constructor-parameter validation. | Real HTTP creation and disabled/confirmation tests |

Final pass/fail counts and external boundaries are recorded in [status.md](status.md). Browser UI review and live-provider acceptance remain outside this P01 packet.
