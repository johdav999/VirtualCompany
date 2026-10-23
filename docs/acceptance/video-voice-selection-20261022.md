# Voice selection acceptance

Local Virtual Company marketing Content workspace, Facebook test company, existing briefs. API and Web started using `.codex-build/meta-setup/run-isolated.ps1`; VideoAIAgent started using its existing environment and `src/api/main.mjs`.

| ID | Severity | Finding | Acceptance | Result |
| --- | --- | --- | --- | --- |
| VOICE-01 | P2 | Provider selection lacked a voice selector; OpenAI renderer hardcoded Coral. | Provider-specific catalog appears, selection reaches frozen request and speech adapter. | Verified with live catalogs and fixture requests. |

Implementation: company-authorized catalog route; read-only provider catalog lookup through the local studio; optional backward-compatible VoiceId request field; server validates catalog membership; immutable narrationSettings participate in the input hash. The renderer now validates and applies OpenAI voice choice. ElevenLabs retains its existing voice settings path. UI clears stale provider choices while loading and blocks creation without an available voice; errors offer a retry.

Validation:
- 69 API marketing video tests passed, including provider-specific voice acceptance, unknown voice rejection and frozen render input.
- 2 Web panel tests passed, including switching providers and forwarding selection.
- Renderer syntax/provenance check and all 54 tests passed with fake providers.
- Live local studio returned 13 OpenAI voices and 32 ElevenLabs account voices.
- In-app browser: selected OpenAI Nova, switched to ElevenLabs and selected Bella. Screenshot: ../design/references/video-voice-selector-live.png.
- No paid preview, speech generation or video render submitted. Actual audio quality was not assessed. Timing estimation remains unchanged and cannot guarantee measured speech duration.

OpenAI built-in voice reference: https://developers.openai.com/api/docs/guides/text-to-speech#voice-options
