# Marketing video production — first milestone

Marketing content briefs can create a real video through the independent VideoAIAgent service, follow persisted progress, cancel work and preview/download the resulting draft creative asset. No Node/Python dependencies were added to the VC application.

## Cinetic 2

For multitrack Windows capture, the company-scoped outbound bridge, media library, version 2 timeline and export review, see [Flerspårig Windows-inspelning](marketing-multitrack.md).

New videos in both the local template and AI image animation modes use typography and motion from [Cinetic 2.0.0](https://github.com/Leonxlnx/cinetic/releases/tag/v2.0.0) in VideoAIAgent. The renderer records the exact version and upstream revision as `cineticKit` in the production QA result. The AI mode continues to animate still images and supports the existing optional narration and music providers.

Use the updated VideoAIAgent installation and restart that service to load the new renderer. The Virtual Company API and database need no migration for this upgrade. A repeat submission for the same brief version and settings still opens the existing video. Use **Request changes** or change the render settings to create a new version.

Windows acceptance on 2026-11-30 used a disposable Virtual Company database and an isolated VideoAIAgent copy. The template job imported a six-second 1280 × 720 H.264/AAC MP4 at 30 fps. The renderer, Virtual Company record, and downloaded file reported the same SHA-256. Both automated QA checks passed, and a repeated submission returned the same video ID. VideoAIAgent passed 57 tests and the focused Virtual Company API suite passed 79 tests.

The AI image-animation composition rendered a 12-second 720 × 1280 fixture with local test images and music. Automated checks passed with visual and audio warnings recorded for review. Provider calls and creative approval were outside this verification. The Windows renderer requires 2 GiB of free space on the volumes used for the job store and render project.

## Local Windows setup

The development API configuration enables local template video production at port 4310; paid AI remains disabled. Other environments default to disabled. Start VideoAIAgent with `npm.cmd start` in its repository after its Windows prerequisites are installed. The normal local address is `http://127.0.0.1:4310/`. Set these environment variables **on the VC API process**, then use the existing API startup procedure:

```powershell
$env:MarketingVideo__Enabled = 'true'
$env:MarketingVideo__BaseUrl = 'http://127.0.0.1:4310/'
$env:MarketingVideo__AllowAiProduction = 'false'
```

Apply `20261017091546_AddMarketingVideoProduction` using the repository's normal EF migration workflow. Local SQL Server and Docker SQL Server use the same migration. The API must share the Windows machine with the renderer. A hosted API's loopback address does not reach a user's workstation. Remote authentication/connectivity and Azure hosting remain future work.

Open Marketing, choose Content, then Create video on a content brief. The default local template produces three text scenes with a synthesized score and no AI charges. The duration choices are 6/12/20/30 seconds; portrait, landscape and square are available. Local template production does not interpret detailed visual direction.

Paid AI production is a separate opt-in with `MarketingVideo__AllowAiProduction=true`; configure providers in VideoAIAgent, never the browser. AI narration uses the renderer's OpenAI narration option. Paid AI generation/narration was not exercised in this milestone's live acceptance.

## Ownership and contracts

- Shared owns `CreateMarketingVideoRequest`, `MarketingVideoDto` and the configuration response.
- Application owns the use-case and normalized production client contracts.
- Infrastructure.Sales owns `MarketingVideoService`, the loopback HTTP adapter and `MarketingVideoWorker`.
- Persistence owns company-scoped `MarketingVideoProduction` mapping; Persistence.Migrations owns schema upgrades.
- API owns authorized Marketing routes; Web owns the existing content-brief panel and typed API client.

API routes:

| Route | Purpose |
| --- | --- |
| `GET /api/marketing/video-production/config` | Report enabled modes |
| `GET /api/marketing/content/{briefId}/videos` | List production records for the company and brief |
| `POST /api/marketing/content/{briefId}/videos` | Queue a version-bound declarative request; manager permission required |
| `POST /api/marketing/videos/{id}/cancel` | Persist cancellation; manager permission required |
| `GET /api/marketing/videos/{id}/content` | Stream an imported draft for internal review |

All API routes require resolved company access and Marketing responsibility. The browser preview route `/marketing/video-preview/{company}/{id}` forwards through the company API transport. It does not expose the renderer URL or bypass API authorization.

The relational request records company/actor/brief/version/campaign, frozen input and hash, external job identity, actual state/progress, failures, cancellation, lease and artifact linkage. Background execution persists the external reference before media import. A stable business key is reused for uncertain submissions. Concurrent claimants use conditional database updates, a three-minute lease and concurrency checks. Expired claims recover after interruption. Poll failures back off to five minutes; they do not create another provider job.

Duplicate creation with the same frozen input and brief version returns the existing record, including terminal jobs. Changing options or the brief/version requests different output. Cancellation after a lost submission response first reconciles the same external job. No automatic retry starts another paid attempt.

Successful media is limited to 128 MiB, validated by MP4 signature and SHA-256, then written through the existing company document storage. The draft asset retains source/output hashes and job/brief lineage. Technical QA, creative findings and human review remain separate. Internal review preview/download is available while the creative asset remains pending a safety scan; existing approval/publication/download policy outside this review route remains unchanged. This milestone never approves or publishes an asset.

## Verification

```powershell
dotnet test tests/VirtualCompany.Api.Tests/VirtualCompany.Api.Tests.csproj --filter FullyQualifiedName~MarketingVideoProductionTests
dotnet test tests/VirtualCompany.Web.Tests/VirtualCompany.Web.Tests.csproj --filter 'FullyQualifiedName~MarketingVideoPanelTests|FullyQualifiedName~MarketingWorkspaceSurfaceTests|FullyQualifiedName~MarketingOperationalJourneyTests'
```

The tests cover duplicate identity, reload-visible state, lost responses, cancellation before/after submission, cancellation after an uncertain submission, bad media hashes, tenant isolation, stale brief versions, invalid options and paid-production disablement. Unit media is explicitly a small signature fixture, not proof of rendering.

`MarketingVideoSqlServerTests` additionally exercises migration down/up, unique identity, model consistency and competing claims in a uniquely named disposable database when `VIRTUALCOMPANY_SQLSERVER_TEST_CONNECTION` is configured. Local SQL Express acceptance passed. It does not migrate a user's existing company database.

For real browser/render acceptance, build `tests/VirtualCompany.Workspace.Uat`, then start its DLL from the repository root with `VIDEO_PRODUCTION_UAT=1`, `VIDEO_PRODUCTION_UAT_URL=http://127.0.0.1:4318/` and `ASPNETCORE_URLS=http://127.0.0.1:5398`. Start an independent VideoAIAgent store on port 4318. Start VC Web on port 5399 with `ApiBaseUrl=http://127.0.0.1:5398/` and DevelopmentAuth subject `video-owner`, email `video-owner@example.com`. The disposable profile is at `/_uat/video/profile`; production companies and provider accounts are not used. The fixture exercises the real composed API and real Windows render, with a disposable SQLite company database and test storage adapter. SQL Server persistence is validated separately by the SQL suite.

The generated [design reference](design/references/marketing-video-production-reference.png) and [generation prompt](design/references/marketing-video-production-reference.md) were created before UI implementation. Existing product components remain authoritative.

## Acceptance evidence — 2026-10-17

- API/Web build passed. Eleven backend scenarios, one SQL Server scenario and eighteen focused Web/Marketing regression checks passed.
- Browser submission, page reload, real progress and decoded in-page MP4 playback passed against the disposable composed API.
- Native output: H.264 + AAC, 720×1280, 30 fps, 12.000 seconds, 577842 bytes.
- SHA-256: `1a35d378588f9c9b453e1c889403362b5d52adadd9ff6e8ab01a55f16f50ab6d` matched the renderer output and VC download.
- Local media/logs/captures are retained under the adjacent VideoAIAgent repository's ignored `data/vc-integration/`.

Acceptance covers local template production on Windows. Paid AI/narration, production data migration, Azure, scene editing and automatic publishing are outside this result.


## Milestone 2: immutable revisions and creative approval

Apply `20261017162407_AddMarketingVideoRevisionReview`, then restart API/Web. The migration assigns each existing video its own version-one family and backfills its checksum from the existing creative asset. It preserves existing media and does not infer approval. SQL Server downgrade/upgrade with existing videos was verified in disposable SQL Express databases.

On the latest completed video, choose **Request changes**. Enter feedback and, for a local template, edit the headline, message, call to action, duration or format. Local templates apply explicit changes; feedback alone is retained for review and does not invoke AI. AI productions append feedback to the bounded production brief and remain subject to the installation's paid-provider switch. Both modes create an independent job and immutable asset version, preserving the previous video.

The completed replacement defaults to a side-by-side comparison with its parent. Each player has its own QA evidence. **Review for approval** opens a checksum-bound review through the shared VC approval coordinator. Confirm picture/sound review and approve the selected version. Creative approval does not pass safety scans, approve the marketing brief, publish media or set the renderer's `shipReady` flag.

Only the current completed version of an unchanged brief can be approved. The evidence digest binds source input, source brief/version, output checksum, actual stored bytes, QA, asset version and successor identity. A changed brief, input, QA report or stored MP4 invalidates a previous review token; an already approved version is exposed as stale when its current evidence differs. Requesting a successor supersedes the parent's approval while retaining historical reviewer/date and the shared approval record. No approval is copied to the replacement.

Additional authorized Marketing routes:

| POST route | Contract |
| --- | --- |
| `/api/marketing/videos/{id}/revisions` | Expected review version/checksum, feedback and explicit local-template edits |
| `/api/marketing/videos/{id}/approval-review` | Expected review version/checksum; returns the shared approval ID and review token |
| `/api/marketing/videos/{id}/approve` | Exact approval ID/token, decision idempotency ID and picture/sound confirmation |

All writes require CompanyManager policy plus Marketing access. The new `marketing_video_review` target handler lives in Infrastructure.Sales and uses the shared approval service for reviewer permissions, review binding, decisions and audit. Independent read/write checks preserve company isolation. Serializable revision creation, concurrency tokens and unique family/version/parent indexes prevent branching or duplicate replacement jobs. An identical revision replay returns the same child; different feedback or edits against an already superseded parent require opening the newest version. Failed/cancelled replacements remain visible and never inherit approval or automatically repeat paid production.

Verification: `MarketingVideoProductionTests` now includes revision/review scenarios; `ApprovalTargetHandlerTests` covers handler ownership; `MarketingVideoVersionReviewTests` covers comparison, feedback, confirmation and parent-refresh preservation; `MarketingVideoSqlServerTests` covers legacy backfill and upgrade. See [milestone-two acceptance](acceptance/marketing-video-milestone2.md) and the [design reference](design/references/marketing-video-revisions-reference.png) / [prompt](design/references/marketing-video-revisions-reference.md).


## Third milestone: approved video publication

Facebook Page video publishing now uses the shared Marketing publication approval and durable channel queue. See [publishing setup and recovery](marketing-video-publication.md) and [acceptance evidence](acceptance/marketing-video-milestone3.md). Local fixture acceptance is complete; a real provider post remains pending authorized live acceptance.
