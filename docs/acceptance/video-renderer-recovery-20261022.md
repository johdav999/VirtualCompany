# Local video renderer recovery — 2026-10-22

Profile: existing local API/Web and isolated Facebook test company; VideoAIAgent checkout at `C:/Users/Johan/source/repos/VideoAIAgent`. No production source changes.

| ID | Severity | Finding | Acceptance |
| --- | --- | --- | --- |
| VIDEO-001 | P1 | Video production enabled with loopback URL port 4310, but the separate renderer service was not running. Existing jobs correctly deferred with service-unavailable evidence. | Started the existing renderer with `npm.cmd start`; health reports rendering and durable queue available. Existing 20-second request resumed without a new VC request. |

Renderer job `2a2007e6-d583-4ac9-9509-9735d6400bab` completed in one attempt with technical QA passed and SHA-256 `6aba5234045097f4679209dadb186305af50738d8985e30ac6c332f8fa57595d`. Virtual Company imported it as video `6b53b858-94bf-4ba4-b96c-77712a635b0a` and displays “Draft video ready for review”. Browser video metadata confirms 20 seconds, 720x1280, readyState 4 and no media error. Evidence: `artifacts/video-renderer-recovered.png`.

Renderer remains running in managed session 41191. Added startup and recovery guidance to `docs/marketing-video-publication.md`. The selected workflow was the local template: no new AI provider call, creative approval, or Facebook publication was performed. Old archived cancellation requests retain worker reconciliation; their remote completion was not part of this acceptance.
