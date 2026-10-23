# Content brief validation — 2026-10-22

Local Web/API, isolated Facebook test company, Development manager. Uses the existing UAT profile in `video-package-removal-20261022.md`.

| ID | Severity | Finding | Result |
| --- | --- | --- | --- |
| CONTENT-001 | P1 | A 2,639-character Purpose exceeded the domain's 2,000-character limit. The form had no validator and the generic command error replaced the whole workspace. | Fixed and verified: field limits, visible Purpose guidance, validation summary, and inline save errors preserve the form. API returns the domain validation detail as HTTP 400. |

The API log identifies `MarketingContentBrief` Purpose normalization as the rejection source. No schema or length policy was changed. Create-content failures now use the content form's error state rather than the dashboard load-error state.

One API regression passes for 2,001-character rejection with a useful message and 2,000-character successful creation. One component regression passes for blocking overlong submission, preserving text and workflow, and allowing correction without reload. API and Web builds pass with existing unrelated warnings.

Recovered the user's form via Try again before restarting the owned test hosts. Restored every textbox unchanged, then submitted the invalid form in the actual browser. The inline Purpose message appears, the form remains visible, and all original textbox values match, including all 2,639 Purpose characters. No new brief or external post was created during browser verification. Evidence: `artifacts/marketing-purpose-validation.png`.

## CONTENT-002 — Submission readiness reported as a server failure

The subsequent HTTP POST to `content/ee326ac3-e501-43a6-a251-75eb75eb9ccb/submit` threw an unhandled InvalidOperationException because the brief had no content variants. This was content submission, not a video renderer error. Severity P1: the expected validation hid the workspace behind a generic server error.

The endpoint now maps the expected domain conflict to HTTP 409. The Content submit action first loads readiness issues and keeps the workspace visible when they block submission; request failures use a local action error. Backend submission still enforces its own readiness gate.

Verified: two API validation regressions and one content component regression pass; API/Web build. In the actual local SQL-backed browser, submitting the same Virtual company brief displays “Add at least one content variant before requesting review.” Content workflow remains visible and no Marketing unavailable heading appears. Evidence: `artifacts/marketing-submit-readiness.png`. No content approval, new render, or Facebook publication was performed.
