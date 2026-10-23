# Company logo local acceptance - 2026-10-18

Implemented optional onboarding upload, persisted company settings, company-scoped owner/admin editing and template-video forwarding. Storage uses the existing branding JSON; no migration was added.

## Automated verification

- API: 78 passed across MarketingVideoProductionTests, CompanyLogoVideoClientTests and CompanyOnboardingIntegrationTests. Covers upload/replace/remove, stale saves, company and role boundaries, malformed images, onboarding persistence, frozen inputs and new package identity.
- Web: 19 passed across CompanyLogo, MarketingVideo and ResponsibilityOnboardingSurfaceTests. Includes real parent binding, upload callbacks/removal and offline onboarding preservation.
- Domain: 2 passed for PNG structure, size/dimension/CRC bounds and legacy remote-reference handling.
- API and Web builds succeeded with existing warnings. No renderer source changed.

## Browser and Windows rendering

Used isolated local API 5498, Web 5399 and renderer 4318. The user's existing renderer on 4310 and the unrelated listener on 5398 were preserved. Saved the repository's teal VC monogram fixture through the UI, reloaded Settings, confirmed onboarding preview and generated an actual six-second template video. This fixture is not the user's Prosa logo.

Output: H.264/AAC, 720 x 1280, 30 fps, 6 seconds, 351722 bytes. SHA-256: 51e4a0e50548a770fa5ece4479d3359a2b0b990dbac34c39b3cf28cbdba6c97f. Imported checksum matched the output bytes; the thumbnail visibly contained the uploaded monogram. Production record ba03aea2-a7b9-4a7e-88d8-21ff7b88bc24 remained unreviewed and not ship-ready.

Fixed a Razor string-binding defect caught by browser testing and scoped the child file input correctly after narrow-screen testing found its intrinsic width exceeded the card. Final 390-pixel viewport check: file input and uploader both 245 pixels, document width 375 pixels. Desktop and mobile screenshots show the saved preview and controls.

Evidence is retained in the adjacent VideoAIAgent ignored data/company-logo directory: logo-settings-final.png, logo-mobile-final.png, onboarding-logo-verified.png, branded-video.mp4, branded-video.probe.json, branded-thumbnail.jpg, video-evidence.json, api-final.log, web-final.log and domain-tests.log.

All acceptance used disposable local data. No Facebook Page, publication, paid generation or Azure deployment was performed. Technical checks are not human creative approval.
