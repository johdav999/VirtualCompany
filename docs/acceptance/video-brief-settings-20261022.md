# Video settings from the brief

Local Virtual Company Web, Marketing > Content, Facebook Test company.
Build: 2026-10-22; managed host `.codex-build/meta-setup/run-isolated.ps1 -HostRole web`.

| ID | Severity | Finding | Acceptance | Status |
|---|---|---|---|---|
| VIDEO-SETTINGS-01 | P2 | Form always initialized to 12 seconds / portrait despite explicit brief instructions. | Existing 20-second / 16:9 brief opens with 20 seconds / Landscape; manual changes survive same-brief rerenders and reach the create request. | Verified |

The form now reads explicit supported durations and aspect ratios or format names from Purpose when loading a brief or a new brief version. Explicit Production instructions take precedence. Scene ranges are ignored. Missing, ambiguous, or unsupported values retain the existing defaults. Settings remain editable; polling does not reapply defaults.

Validation: 10 focused MarketingVideoPanelTests passed, including parser fallbacks and manual overrides in submitted requests. Web built successfully with existing unrelated warnings. Reloaded the live Content page and opened the newer brief: 20 seconds and Landscape selected, narration estimate recalculated for 20 seconds. No paid render started, no stored briefs or existing videos changed.

Evidence: [Live form](../design/references/video-brief-settings-live.png).
