# Explicit video prompt repair

Root cause verified in the isolated local SQL database: brief 71972de6-ad41-4ba6-9a31-a7a167e878df has a 1,878-character revised Purpose and a 1,984-character Key message containing the earlier full creative prompt. Exact substring deduplication cannot remove these different revisions. Combining them plus speech and production context exceeded the renderer's 4,000-character contract.

The video panel now exposes a Video prompt initialized from Purpose, with a live 2,000-character counter. The optional VideoPrompt wire field explicitly replaces the combined Purpose/Key message creative direction for that render. Existing callers without the field retain compatibility. Required claims, evidence, production context and explicit narration remain included; nothing is silently truncated. The source brief is not modified.

Regression evidence: two focused API tests passed (stale message excluded by reviewed prompt; genuinely distinct oversized input still rejected). Two Web panel tests passed, including explicit prompt forwarding. API and Web builds succeeded. No paid generation submitted.

UAT PROMPT-01 (P1): hidden old Key message made a short visible prompt fail. Fixed with explicit video creative direction; browser evidence in ../design/references/video-explicit-prompt-live.png. Backend acceptance verified through fixture API submission rather than a paid live render.
