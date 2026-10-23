# 4K cinematic footage preparation — 2026-10-23

User scope: prepare fixes only; keep the existing budget and do not generate paid replacement footage. Zero paid provider requests were made in this session. The existing app-linked video and its original QA evidence were preserved.

## Delivered preparation

VideoAIAgent now includes `scripts/cinematic-finisher.mjs`, invoked with `npm.cmd run film:cinematic -- <finishing-directory>`. The directory contains `cinematic.json`, named MP4 source clips and the already reviewed WAV soundtrack. This is an operator finishing tool; it is not yet wired to the Marketing generation button or to a live video provider.

The compositor accepts 2–6 checksum-bound motion-video files, requires 3840x2160 source dimensions, enforces exact frame timing, and refuses to enlarge or loop a shorter source. It creates a 3840x2160/30fps MP4, preserves the reviewed audio, uses six-frame dip transitions and separately composited closing text, applies debanding, and verifies output duration, frame count, audio and resolution before writing acceptance evidence. It does not add workspace-name watermarks or extract captions from the brief. Source resolution checks cannot independently prove a provider's native-generation provenance; original request IDs and checksums remain recorded for review.

For this brief, the intended shot frame counts are 120, 120, 210 and 150 (4/4/7/5 seconds). Closing text starts at 15 seconds: `VIRTUAL COMPANY` / `Your AI workforce. One connected business.` The reviewed 35-word Coral narration and music can be reused from the retained job; no new TTS purchase is required.

The Marketing mode is now labelled `AI image animation (paid)` and explicitly states its limitation. The backend rejects requests explicitly requiring 4K or cinematic/live-action/motion footage before inserting or submitting a paid job. This protects the current installation from silently producing another 720p still-image draft. Background status polling preserves actionable command errors until an explicit refresh or new action.

## Artifact repair evidence

The original spike at frame 402 coincided with an H.264 I-frame at 13.4 seconds. PNG frames and a stable GPU transform alone did not remove it; those attempts were not accepted as fixes. The accepted renderer change uses PNG frame transport and a near-lossless CRF-1 intermediate, then applies debanding in the final CRF-16 H.264 encode. No QA thresholds or ignore ranges were changed. The speculative GPU transform change was reverted.

Isolated re-render of the existing assets: `VideoAIAgent/data/films/local-lossless-check-1792730927924/out/preview-1792731366234-47492.mp4`.

- Exactly 20 seconds, 600 frames, 1280x720. This verifies the artifact repair only; it is still animated imagery.
- Forensics failures: 1 -> 0. Warnings: 20 -> 9; residual banding warnings remain candidly recorded.
- Technical, forensic, lint and audio gates passed. Human creative approval remains required.
- Output SHA-256: `7910016f4afb626d2e74bb97747a35929f84ca2fb41a8cfd165850b0cbfc0795`.

Native Windows 4K compositor fixture: `VideoAIAgent/data/cinematic-fixture-1792730918718/out/cinematic-3c1afffc-3493-4458-8f0e-594e2ce99e01.mp4`, 3840x2160, 30fps, 180 frames, six seconds, with moving synthetic test media and closing typography. It is a local fixture, not generated customer footage. SHA-256 `393e64d6275341784641b874a3247e02e271ff8dd1dcf7389b733dbe984fcb5e`.

Validation: renderer syntax/vendor/version checks and 57 tests pass; three API capability-guard cases pass; eleven Web component cases pass, including preservation of create errors across a polling interval. Existing unrelated compiler warnings remain.

## Pending production

No 4K replacement of the user's video was generated. fal connection discovery returned reauthentication required. Native 4K Kling V3 is documented at https://fal.ai/models/fal-ai/kling-video/v3/4k/text-to-video with a published rate of USD 0.42 per second; 20 seconds is approximately USD 8.40 before retry allowances. This exceeds the remaining prior test budget. The user chose preparation only. Provider authentication, funded authorization, actual footage generation, creative review, provider wiring and app import of a new version remain future work.

Issue ledger: flash repair verified; banding improved with nine residual warnings; 4K fixture composition verified; actual cinematic footage generation intentionally deferred by the user's budget decision.
