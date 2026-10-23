# Picture and sound controls acceptance — 2026-10-22

P1: narration provider hard-coded; music provider absent; local renderer extracted creative direction as captions.

Changes: shared creation request carries music/voice providers, optional explicit spoken script, and three on-screen caption fields. Server validates allowed providers and rejects paid audio on template mode. Local templates always use explicit templateEdits rather than extracted brief text. AI voice-over is an authoritative single-column Voiceover table; prior brief text is retained as flattened context so prior scripts cannot become extra spoken segments. The renderer's existing parser gives this table precedence. Dedicated UI extracts explicitly labelled voice-over lines for review and allows editing; blank script requests AI-written narration. Installation paid-AI gate remains enforced.

Checks: 63 MarketingVideoProductionTests passed; 3 focused Web tests passed. Renderer validateProductionInput smoke confirmed exact spoken text and both ElevenLabs provider selections with no paid calls. Live desktop verified caption fields, music and voice controls, and explicit disabled-installation explanation. Existing draft form restored after restart.

Limitation: live paid synthesis not exercised because AllowAiProduction is false. Existing videos are unchanged; new settings apply to new video requests. No production provider costs or publication incurred.

Evidence: ../design/references/video-picture-sound-controls.png

## Follow-up: local enablement verified

Root cause of still-disabled selectors: local API Development configuration had AllowAiProduction=false although renderer /v1/production-config reports both OpenAI and ElevenLabs configured. The isolated meta test launch script now overrides MarketingVideo__AllowAiProduction=true; repository-wide production settings remain unchanged. Initial panel mode uses AI production when available and selects OpenAI narration when labelled speech was extracted. Explicit user choices remain stable during polling.

Three focused UI tests passed with assertions for initial AI mode and extracted narration. Live screen verified both provider selectors are enabled and selectable, and all four voice-over passages are extracted without scene/visual/production instructions. Form is left at 20-second landscape, ElevenLabs music and narration for review. No paid render started; configured flags do not prove provider quota or synthesis success.

Evidence: ../design/references/video-ai-audio-enabled.png
