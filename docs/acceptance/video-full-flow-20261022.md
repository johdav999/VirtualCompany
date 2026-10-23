# Full video generation test — 2026-10-22

Environment: local Windows Virtual Company Web 7125, API 7120, VideoAIAgent 4310; Facebook Test company. Operator authorized the supplied brief, 20 seconds, landscape and up to USD 5 total provider spend. No publication or approval performed.

## Result

Created from the live Content form using brief `71972de6-ad41-4ba6-9a31-a7a167e878df`, explicit 1,878-character prompt, 35-word supplied script, OpenAI Coral and Cinetic composed music. No new paid retry was needed. Renderer job `7294e99b-93a0-4571-b1dc-fde7497c90bd`; Virtual Company production `7f9ee7ef-4638-4438-9c06-7cc9a3afe97d`.

Generation, two review rounds, artifact import, browser playback and download completed. ffprobe confirms exactly 20 seconds, 1280x720, 30fps H.264 and AAC. The narration timing report retains the exact supplied script and `truncated: false`. Browser playback advanced with readyState 4 and no media error. Downloaded through the app to `C:/Users/Johan/Downloads/video.mp4`.

Artifact SHA-256: `bff53abae30e5188ecff3451ae0329eba588c5f44c128d59458749ba0d4b4774`.

Recorded planning, image and review tokens estimate USD 0.745728 at published standard rates, plus short TTS usage. This is a usage-based estimate, not the provider invoice. Sources: https://developers.openai.com/api/docs/pricing and https://developers.openai.com/api/docs/models/gpt-4.1 .

## Findings and fixes

| ID | Severity | Finding | Fix / acceptance | Status |
|---|---|---|---|---|
| VIDEO-E2E-01 | P1 | Prior portrait render failed with ENOSPC during audio bundling, after paid generation. | Renderer checks 2 GiB working headroom before provider calls and again before rendering. | Implemented; low-space fixture passes. Real machine had about 6 GiB free. |
| VIDEO-E2E-02 | P2 | Retained disk failure appeared as a generic error. | Map ENOSPC to safe actionable guidance; refresh retained generic summaries read-only. | Verified in live app for previous failed version. |
| VIDEO-E2E-03 | P2 | Creative QA reports frame-402 spike, gradient banding and limited loudness range. | Retain draft and evidence, without marking creative approval or ship readiness. | Open creative review; technical delivery succeeds. |

Validation: renderer `npm.cmd run check` and all 55 tests passed; two API retained-error integration cases passed. Builds have existing unrelated warnings. Renderer and API restarted with fixes after completion; no paid operations replayed. User briefs and earlier versions retained.

Scope limits: output is a 720p animated-still draft, not the brief's requested 4K cinematic footage. It uses three generated scene images and workspace branding. Technical success does not establish full creative fidelity or approval. No Facebook posting tested or performed.

Evidence: [Live completed draft and actionable disk error](../design/references/video-full-flow-live.png).
