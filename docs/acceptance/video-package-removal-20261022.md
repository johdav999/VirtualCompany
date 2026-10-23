# Video package removal — 2026-10-22

Profile: local Virtual Company Web/API, isolated `virtualcompany_meta_test_20261022` SQL Server database, company `15010331-746d-4fa2-ba51-81ac4e49bff0`, Development company manager. Existing Meta grant and disabled publishing configuration retained.

| ID | Severity | Finding | Acceptance and evidence | Result |
| --- | --- | --- | --- | --- |
| PKG-001 | P2 | Cancelling three renders left an unwanted package permanently visible, including while the renderer was unavailable. | Remove package archives it and durably requests cancellation of every unfinished family version in the same transaction. Package disappears after reload; brief, versions, and exports remain. | Verified in local SQL-backed browser and focused tests. |

Added a manager-authorized, company-scoped archive endpoint. Repeated removal is idempotent. Workers retain their existing cancellation/reconciliation path, independent of package visibility. Finished renders and existing exports are preserved. The migration adds only nullable `ArchivedUtc`; the main local database was not changed. The same EF migration supports local and Docker SQL Server.

Creating exactly the same frozen package again reports that it was removed; changing duration or revising the brief allows a new package. No removed package is silently resurrected.

Validation:

- 55 backend Marketing video tests passed, including cross-company archive rejection, repeated archive, durable list filtering, queued/submitted cancellation, and completed render/export preservation.
- 2 package component tests passed, including the typed archive request and refreshed empty package view. API and Web built; existing unrelated warnings remain.
- Applied `20261022143643_ArchiveMarketingVideoPackages` to the isolated SQL database. EF reports no pending model changes.
- On the actual Content page, clicked Remove package on the unwanted Test package. Reload confirmed zero package cards and the Test brief still visible.
- Before: `artifacts/video-package-remove-before.png`. After reload: `artifacts/video-package-remove-after.png`.

The live renderer was unavailable. Remote cancellation completion is not claimed; requests are durable and will reconcile when it returns. No Facebook publication was performed.
