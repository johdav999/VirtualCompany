# Video brief length acceptance — 2026-10-22

P1: Video creation rejects a Purpose below 2,000 characters as exceeding 4,000.

Root cause: MarketingVideoService concatenated KeyMessage and Purpose even when one contained the other, then added production metadata and safety instructions. The 4,000 limit belongs to the renderer's combined input, not the Purpose field. The user's 1,983-character prompt was repeated in Key message with a leading period.

Fix: retain the containing passage once (ordinal comparison); preserve distinct passages and all claims/evidence/safety instructions. No stored brief edits or silent truncation. A genuine combined overflow now reports the combined count and contributing fields.

Regression: MarketingVideoProductionTests: 60 passed, including exact repetition, leading-period repetition, and distinct oversized fields rejected without creating a job. API rebuilt and restarted in the isolated local test environment.

Live verification: existing brief 49d928bc-68b3-40fa-a8b0-6cf117867573 accepted unchanged for 20-second landscape local template; reached Preparing at 5 percent. No paid AI or publication. Screenshot: ../design/references/video-brief-length-fixed.png.
