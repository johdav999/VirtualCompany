# Content studio and saved brief editing — 2026-10-23

Profile: Virtual Company, local Blazor Web / SQL Server test company, Marketing manager.
Route: `/marketing?section=Content&companyId=15010331-746d-4fa2-ba51-81ac4e49bff0`.
Launch: `.codex-build/meta-setup/run-isolated.ps1 -HostRole api|web`; publishing disabled.

## Findings and acceptance

| ID | Severity | Finding | Acceptance and evidence | Result |
|---|---|---|---|---|
| CONTENT-01 | P2 | Every brief expanded into a long production page | Searchable brief list; exactly one selected workspace; Brief / Video / Package views. Desktop overview fits 2071 × 1244. | Verified in browser |
| CONTENT-02 | P1 | Saved briefs had no edit operation | Edit title, purpose, audience, channel, language, CTA, objective, funnel stage, message and offer. Save remains after reload. | Verified in browser and API tests |
| CONTENT-03 | P2 | Channel and language were free text | Select lists in create and edit; preserve existing custom values. | Verified in browser and component tests |
| CONTENT-04 | P1 | Revisions must not rewrite existing video inputs or reuse approvals | Expected-version check, tenant/manager boundary, draft revision, audit, retained original video version; stale approvals blocked. | API tests passed |
| CONTENT-05 | P2 | Old stylesheet remained cached after UI rebuild | Scoped CSS URL carries the stylesheet content hash with assembly fallback. Fresh styling verified after ordinary reload. | Verified in browser |
| CONTENT-06 | P2 | Every video player and settings form stacked together | New video / Versions switch, one selected version, side-by-side creative/audio settings on wide screens. | Browser and component verification |

## Persistence proof

Created disposable brief `98cae630-0ba0-489f-b128-2fe4b2d1a36e` in the existing local Facebook test company using the UI. Edited Facebook / English / Small business owners to LinkedIn / Swedish / Swedish business owners. UI reported revision 2. Full browser reload and SQL read both confirmed revision 2 and the three changed values. Removed only this exact fixture (matching company, ID, title and version); original brief count remains 2, with original videos retained. Audit evidence retained.

`../design/references/marketing-content-edit-persisted-live.png` records the saved revision.
`../design/references/marketing-content-editor-reference.png` is the generated design target.

## Automated validation

- 53 focused Web tests passed: content validation/editing, video panels, version review and workspace components.
- 3 new API tests passed: edit after video creation, stale-save rejection, tenant isolation, invalid-field rejection, approved-to-draft revision and audit.
- 7 existing stale video/publication approval regression cases passed.
- API and Web built. No schema change or migration required.
- Provider generation and publication were not exercised; this change incurs no video-generation charges.

## Behavior

Saving edits creates a new draft brief revision. Existing rendered videos remain tied to their original brief revision. To apply changed creative direction, language or audience to the video itself, review the new brief and generate a new video. Published briefs retain the existing requirement to create a new brief.

## Final visual verification

Desktop overview verified after ordinary reload with stylesheet cache refresh. The selected brief, summary, metadata and edit action fit in the desktop viewport. At a 390-pixel iframe viewport, the brief list stacks above the detail; workflow markers and all three tabs fit within the card. The edit form was also inspected at this width. This is responsive browser evidence, not physical-device testing.

- `../design/references/marketing-content-studio-live.png`: final desktop overview.
- `../design/references/marketing-content-studio-mobile-live.png`: final narrow layout.
- Temporary responsive wrapper and its browser tab removed after verification.
