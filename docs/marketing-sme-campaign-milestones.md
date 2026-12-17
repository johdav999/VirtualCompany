# SME marketing implementation plan

The acceptance case is a business owner asking Maya to book ten qualified demos this month. The owner needs to see the goal, the decision holding up delivery, the evidence behind that decision, and the Sales outcome. A published asset, a captured inquiry, a qualified lead and a booked demo represent different events.

## Baseline and screen hierarchy

The previous workspace exposed 15 specialist tabs, four report links, and a global priorities button whose result only appeared on Overview. The saved desktop Content Studio capture shows horizontal scrolling even on a large display. Copy generation was under Experiments, asset generation under Channels, and the calendar primarily linked to other screens. A failed specialist query could displace the whole page. Retain the brief library, exact-version campaign review, existing Sales campaign aggregate, company-scoped credentials, approvals and reconciliation.

Use the [generated visual reference](design/references/marketing-campaign-workspace-sme.png) and its [prompt](design/references/marketing-campaign-workspace-sme-prompt.md). Keep Campaigns, Content, Calendar and Results immediately reachable. Put specialist workflows in a named secondary section. A campaign screen should lead with its name, objective and next action, then show delivery, audience, results and evidence. Use plain-language buttons, icons paired with visible labels, keyboard-operable controls, responsive reading order, and explicit empty, loading, failure and retry states. The mockup's sample values are illustrative. Production screens use current tenant records.

All milestones follow [production implementation](../production-implementation.md), [architecture](architecture-rules.md), [design](design.md), [UI implementation guidance](../ui-instructions.md) and scoped repository instructions. New operator and visitor text needs Swedish equivalents. Model changes require a SQL Server migration and upgrade verification. Public contact, spend and publication use the owning approval, durable execution and reconciliation policies. Completion evidence belongs to milestone 6.

## Gaps against professional SME workflows

| Owner's task | Gap in the previous workspace | Acceptance decision |
| --- | --- | --- |
| Decide what to do next | An owner had to interpret 15 destinations and reconcile several screens. | M5 puts the selected campaign, goal and most urgent decision first. An approval links to the specific item. |
| Brief Maya | Copy and plan generation could invent dates, currency, audience and a call to action. Advice lost the selected campaign or brief. | M2 inherits approved inputs or requests missing ones. M5 scopes advice to the selected record and shows its supporting evidence there. |
| Launch a promotion | Content, offer intake, follow-up and Sales outcomes were disconnected. | M3 connects an approved offer to a public inquiry, optional follow-up and a traceable Sales outcome. |
| Manage follow-up | An owner could see lifecycle definitions but lacked an actionable welcome workflow. | M3 exposes the exact message, eligibility, suppression, review and step counts. |
| Schedule an approved post | The calendar supplied context but required leaving it for most actions. | M4 makes preview, destination, local time, schedule and reschedule available from a slot. |
| Trust results | Competing attribution models inflated totals, and an estimate appeared as measured confidence. | M2 separates identified outcomes, model allocations and uncertain legacy evidence. M3 distinguishes inquiries, qualified leads, accepted handoffs and booked demos. |
| Work on one task during an outage | Independent features loaded together. Selecting one brief fetched unrelated production data. | M5 isolates each primary destination and defers specialist production queries until selected. |

The campaign benchmark groups goals, budget, assets and reporting around one campaign. The scheduling benchmark supports channel filtering and creating a post directly from a time slot. The acquisition benchmark connects a hosted form with a triggered, measurable follow-up. These capabilities define the comparison and acceptance scope. [HubSpot campaign setup](https://knowledge.hubspot.com/campaigns/create-campaigns), [Buffer calendar](https://support.buffer.com/en-us/articles/how-to-use-buffers-calendar-feature-FSSKbH32DN), [Mailchimp signup forms](https://mailchimp.com/help/create-a-hosted-signup-form/), [Mailchimp automation flows](https://mailchimp.com/help/create-customer-journey/).

## M1 · Design and acceptance

- **Dependencies and ownership.** Repository assessment, saved live captures and operating contracts. The integration owner maintains this plan, visual reference and screen hierarchy.
- **Deliver.** Identify the owner-facing journey and specialist paths. Map five audit findings to M2 and M5 and four professional workflow gaps to M2–M5.
- **Verify.** Compare expanded and narrow layouts against the reference. Confirm primary actions describe their outcome and technical details stay behind an explicit disclosure.

## M2 · Draft context and credible results

- **Dependencies and ownership.** Existing Marketing operating loop, company profile, strategy, campaign and measurement services. Independent of M3 and M4.
- **Deliver.** Resolve approved audience, offer, CTA, language, dates, currency and applicable budgets from the owning records. Surface missing consequential inputs before creating a misleading draft. Count identifiable outcomes once, expose competing attribution explanations separately, and label incomplete legacy evidence. Do not mix currencies or present configured weights as statistical certainty.
- **Accept and verify.** Exercise Swedish content and EUR budgets, absent context, two models explaining one sale, separate outcomes with the same amount, incomplete historical records and unchanged model-specific allocations.

## M3 · Acquisition, consent and follow-up

- **Dependencies and ownership.** Marketing briefs, immutable variants, Sales website capture, lifecycle rules and the existing outbound execution path. Own public intake and journey screens plus their tenant-scoped contracts.
- **Deliver.** From a campaign, select its offer and audience, preview the public form, capture consent separately from an inquiry, retain campaign tracking and associate the lead with Sales. Create and revise a welcome flow, inspect entry/exit conditions and suppression in business language, preview a sample contact, and show recorded progress at each step. Surface email availability and required approval at the point of action.
- **Accept and verify.** A scoped test submission appears once for its campaign. A visitor declining follow-up can still inquire. Withdrawing consent prevents delivery. Foreign tenant identifiers, repeated submissions, unsupported providers and uncertain delivery never produce an unapproved send. Sales acceptance and actual meetings have distinct labels.

## M4 · Calendar and publication

- **Dependencies and ownership.** Existing channel connections, accessible destinations, current content versions, delivery worker and exact-version approvals. Own the calendar, schedule commands and provider capability projections.
- **Deliver.** Week navigation, destination filter, local times, content previews and creation from a slot. Show draft, review, scheduled, published and recoverable failure states. Rescheduling must revalidate the exact content and destination and supersede any old actionable schedule atomically.
- **Accept and verify.** Changing weeks displays the correct records across month boundaries and time zones. Changing a schedule cannot send twice. Unsupported combinations explain what the operator must change. Exercise tenant isolation, concurrent edits, retries and DST boundaries. A live external post requires a separately authorized destination and operation.

## M5 · Campaign workspace and contextual Maya

- **Dependencies and ownership.** M1 design plus M2–M4 integration contracts. The integration owner maintains the dashboard, application navigation, content tools, campaign detail and contextual reasoning requests.
- **Deliver.** Present one campaign at a time with goal, next decision, evidence, budget, assets and scoped routes to scheduling, acquisition and results. Place draft and creative tools under Content. Retain specialist routes and return paths. Render Maya's answer beside its trigger with actionable links, source evidence and recoverable errors. Scope the analysis to the current campaign or brief where available. Load only the selected section's dependencies.
- **Accept and verify.** A manager can open a campaign, review or draft its content, open the correct approval, schedule the asset and find its results without reselecting the campaign. An attribution outage does not block editing content. An answer to a specific brief cannot be mistaken for another brief's answer. Test existing deep links and tenant selection.

## M6 · Integrated release checks

- **Dependencies and ownership.** M2–M5 integrated in the same checkout. The integration owner verifies the combined changes and records unresolved checks.
- **Deliver.** Focused backend and Web tests, rendered component checks for localized controls, a combined build, and desktop/narrow browser checks against disposable data where available. Exercise the demo campaign from entry to results and verify unavailable evidence is labeled honestly.
- **Done when.** Review the actual differences and report checks executed, failed checks, assumptions and external prerequisites. Fixture delivery and provider sandbox testing are distinct from a real published post or delivered customer email.

## Implementation and verification record

Implemented M1 through M5. In M6 the focused Debug API suite passed 54 tests and the Web suite passed 112, with zero failures or skips. The API suite covers tenant and responsibility checks, write retries, stale approvals and goals, public capture and suppression, Sales evidence, attributed results and the scoped Maya request. The Web suite exercises section routes, lazy loading, localized controls and the disclosure of release requirements.

The desktop and phone browser run uses an isolated SQLite tenant with a simulated publishing destination. The public inquiry and welcome editor captures use the actual Razor components and synthetic offers. The implementation uses the existing Sales campaign and approval records, channel delivery adapters and mailbox pipeline. Production provider delivery and live model-generated advice require separate environment verification. [Browser evidence and reproduction instructions](verification/marketing-sme/README.md).
