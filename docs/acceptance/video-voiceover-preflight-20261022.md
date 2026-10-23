# Voice-over preflight and error diagnostics — 2026-10-22

Root causes: timing was checked only after synthesized audio; the renderer client discarded error.message and the worker persisted a generic message.

Changes:
- Cost-free shared word-budget estimate (2.2 words/sec, 0.4 sec reserve, matching default renderer narration budget).
- Explicit reviewed script required for narration; UI shows count, estimate and budget and blocks Create when over budget. API rejects before row creation/provider submission. Narrated revisions validate retained script against the new duration.
- Actual renderer error.message is retained, control characters removed, capped at the database's 1,000-character limit, and displayed as encoded text.
- Existing generic failed jobs obtain detailed diagnostics using GET only; no retry or state reset.

Boundary: text estimation cannot guarantee exact synthesized timing. Renderer measured-audio checks remain the final safeguard. Empty AI-generated scripts cannot bypass preflight; authors must supply reviewed text first. No paid retry performed during verification.

Validation:
- API marketing video suite: 67 passed. Final adapter/error recovery tests after the 1,000-character cap change: 2 passed.
- Focused web component tests: 3 passed.
- Restarted isolated local API and Web and verified the live content view. The extracted 51-word script shows an estimated 24 seconds against a 25-word budget at 12 seconds; Create video is disabled.
- Both retained failed attempts display actual renderer diagnostics: 24.9 seconds of narration for the 12-second attempt, and 32.5 seconds for an existing 30-second attempt. No new production was submitted.
- Preserved the unsaved content brief form through reload.
- Screenshots: ../design/references/video-voiceover-preflight-live.png and ../design/references/video-voiceover-error-live.png.
