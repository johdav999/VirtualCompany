# Video version deletion acceptance

Environment: local Virtual Company Content workspace, existing Facebook test company. API/Web built and restarted with the isolated local runner.

| ID | Severity | Finding | Acceptance | Result |
| --- | --- | --- | --- | --- |
| DELETE-01 | P2 | Individual video versions cannot be removed from Content. | Confirmation removes only the selected terminal version; tenant isolation, approval/package retention, and worker exclusion remain enforced. | Backend and UI fixture tests passed; live confirmation and Keep version verified. |

Delete version marks a terminal production as deleted and excludes it from the content list and worker claims. Preview access requires ready state and therefore stops serving deleted versions. Audit records, media and lineage remain retained. It is not a physical file purge. Identical deleted inputs cannot accidentally restart a paid job. Active renders must be cancelled and reconciled first. Approval-bound versions and package families are protected.

Validation: 2 focused API tests passed (scoping, active-job rejection, idempotency, list/preview exclusion, no worker restart, approval protection). 2 focused Web tests passed, including confirmation, Keep version and removal after a successful API response. Both application hosts build successfully. Live in-app browser displayed Delete version for retained failed and ready jobs; opening confirmation and choosing Keep version preserved the job. Screenshot: ../design/references/video-delete-version-live.png.

No user video was deleted and no render was submitted. Package protection was inspected in code, not exercised live. No schema change required.
