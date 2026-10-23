# Approved video publication

Implemented 2026-10-17. Virtual Company owns approval and publication; VideoAIAgent remains an independent local renderer.

## User flow

1. Approve the content brief before producing its video. Approving a draft brief later increments its version and requires a fresh video/review.
2. Produce and review the current video version. Approve its exact picture and sound.
3. In the approved version, select a discovered Facebook Page from a healthy Meta connection. Refresh existing Meta destinations to discover the new video capability.
4. Rescan the video using the deployment's authoritative asset scanner. A pending, failed, unavailable, or disabled scanner blocks publication; technical render QA is not a security scan.
5. Enter a caption (up to 2200 characters) and optional future publishing time in UTC. Request publishing approval.
6. Open the canonical Work approval. Its evidence includes caption, destination, time, and video SHA-256. Decide using the shared approval coordinator.
7. Check approval in the video panel or channel queue to queue delivery. With `Marketing:ChannelDelivery:Enabled=true`, the existing background worker uploads once the requested time is due.
8. Refresh publishing status. Upload acceptance retains a provider ID and remains processing until provider verification confirms both ready and published. The worker verifies retained IDs in subsequent cycles; the panel also offers Verify publication. A confirmed publication exposes its Facebook link.

## API and storage

`POST /api/marketing/videos/{id}/publications` accepts `PublishMarketingVideoRequest`: connectionId, destinationReference, caption, expectedChecksum, optional scheduledUtc (UTC). Company manager and Marketing responsibility are required. The service creates/reuses a normal `marketing_channel_action` with action `publish_facebook_video`, then requests separate publication approval. Repeated identical requests reuse the persisted action, including ambiguous or delivered outcomes. Internal payload stores immutable videoId, checksum, caption. No new schema or migration is required beyond milestones 1 and 2.

All prepare, submit, queue and dispatch paths verify current creative approval, actual stored bytes, latest version, unchanged brief and passed authoritative safety scan. The shared publication approval fingerprint also includes current video/scan evidence. The approved brief remains a separate publication-policy gate. Upload reads a bounded copy (128 MiB maximum), verifies its hash and sends those exact bytes as multipart source to Meta's Page videos endpoint, never a public draft URL. Provider credentials stay in the existing protected secret store and destination-specific Page credential.

## Recovery

The durable channel queue owns claims, attempt counts, scheduling, status and provider references. Only explicit rate-limit rejection permits automatic video retries, with exponential delay capped at one hour and configured maximum attempts. Requested publishing time remains immutable. HTTP 5xx, timeout, malformed successful response, missing provider ID or interrupted upload becomes ambiguous rather than being replayed. A claimed upload abandoned for 15 minutes also becomes ambiguous. Known IDs can be verified without resending; missing IDs require an operator to inspect Facebook. Cancellation cannot erase a claimed or uncertain external effect. Verification failure or a missing remote object does not automatically authorize reposting.

The worker checks the persisted company-scoped shared approval result rather than calling the interactive approval reader, which requires a signed-in member. Company-scoped evidence checks remain mandatory in its system scope.

## Deployment and acceptance boundary

### Local renderer startup

The API/Web hosts do not start the independent VideoAIAgent renderer. When local video production is enabled, start it in a separate PowerShell terminal before creating a video:

```powershell
Set-Location 'C:\Users\Johan\source\repos\VideoAIAgent'
npm.cmd start
```

Confirm `http://127.0.0.1:4310/health` reports rendering available. Keep that process running while videos are pending. If Content displays “Video production could not be reached”, restore this service and leave the existing request in place: reconciliation resumes using its stable job identity. Do not create another video just to recover a disconnected renderer.

This milestone implements Facebook Page video only. Instagram Reels, LinkedIn video, X media, resumable large uploads, Azure connectivity, automated replay of uncertain writes and remote renderer authentication are outside this slice. Existing Graph version configuration is preserved (`v24.0` default); operators must configure an app-supported version, approved permissions, Page access and authoritative scanner. Local loopback rendering still does not connect a hosted API to a user's computer.

Provider endpoint references: [Meta Video publishing guide](https://developers.facebook.com/docs/video-api/guides/publishing/) and [Page videos reference](https://developers.facebook.com/docs/graph-api/reference/page/videos/). Official pages returned rate limiting during implementation; HTTP contract tests do not replace live provider acceptance.

Disposable UAT uses `VIDEO_PRODUCTION_UAT=1` and `VIDEO_PUBLICATION_UAT=1` in the existing Workspace.Uat host. The latter registers fixture-only scanning and publishing providers and an explicitly labelled fixture Page; these registrations never run in the normal API. Fixture approval is workflow evidence, not customer creative approval, production security acceptance, or a real social post. Live acceptance requires a designated Facebook test Page, valid authorization and explicit permission to publish the chosen caption/video.


## Local recovery milestone

Connection repair/resume, retained verification reasons, cancellation conflicts, fair backoff batches and local fault scenarios are documented in [local publication reliability](marketing-video-recovery.md). This remains local acceptance; no Facebook Page is required.
