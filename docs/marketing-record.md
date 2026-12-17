# Marketing Record

Open **Marketing → Record** to capture a browser tab or import a take from the Windows companion. A take has a shared clock, source files, recording markers, and editable cuts. Browser media and edits are stored on the current browser profile. Windows originals stay in the local take folder, with `manifest.json` beside the media. Keep that folder to reimport a Windows take on another machine or browser.

## Browser recording and editing

1. For tab capture, open Record in the same browser and profile as the source tab. Select the microphone and camera options, then choose **Record browser tab**. Pick the tab, window, or screen in the browser's source chooser. Enable sharing tab audio when the chooser offers it. Record shows whether the selection supplied app audio. The composition preview shows the selected picture live during capture and returns to playback after the take is saved.
2. Add markers during a take, then stop. Select a take to preview it, adjust the cut, edit the track mix, add music, record another narration track, and choose a landscape or portrait frame. Export creates a local video from the current edit.
3. Use **Transcribe audio** to create an editable transcript from the selected microphone, voice-over, or app audio track. Choose automatic language detection, Swedish, or English. Review the text and apply the timed captions to the current cut when they are ready.
4. Use Maya to plan the shoot or analyze a selected take. Analysis sends a few low-resolution frames, marker times, and any transcript text you enter. Review and apply the proposed cut or narration script. Generated narration requires an explicit approval in the workspace and must be enabled for the deployment.
5. Choose **Render on server** to make an MP4 from the full-resolution tracks and the current draft. The workspace uploads originals in resumable chunks and shows the state of the queued render. The completed download reflects the edit that was submitted.

## Windows recorder

From the repository on Windows, run `scripts/install-marketing-recorder.ps1` in PowerShell. It publishes the x64 companion and registers the **Open Windows recorder** link for the current Windows user. Use `-SkipBrowserLink` for a standalone installation. `-FrameworkDependent` requires the .NET 9 Desktop and ASP.NET Core runtimes.

To send start, stop, test, or marker commands from Record, configure the sources in the Windows recorder and select **Allow browser control**. Paste the temporary code into Record. The code applies only to the current recorder instance and expires after four hours. Select **Revoke browser control** to end access sooner. The companion displays the actual recording and save state.

Select **Show live preview** in **Windows recorder controls** to see the picture during a Windows take. Allow local network access if the browser asks. The preview is silent and uses the loopback connection to the companion on this computer. Import the take to edit the original tracks.

Install a Windows FFmpeg build containing `ffmpeg.exe`, `ffprobe.exe`, and the `gfxcapture` filter. Check the filter with `ffmpeg -hide_banner -h filter=gfxcapture`. Put the binaries on `PATH`, in the companion's `media-tools` folder, or set `VC_RECORDER_FFMPEG_DIRECTORY` to the folder containing both. App audio isolation uses the WASAPI process-loopback API on Windows build 20348 or later. [FFmpeg Windows downloads](https://ffmpeg.org/download.html#build-windows), [WASAPI application loopback](https://github.com/microsoft/Windows-classic-samples/tree/main/Samples/ApplicationLoopback)

| Source | Setup |
| --- | --- |
| Windows app or borderless game | Choose **Window**, select the actual application window, then choose **Selected window** for app audio. |
| Separate pop-up windows and menus | Choose **Display**, then pick the target app separately for isolated audio. The entire selected display is visible in the take. |
| Exclusive-fullscreen game | Select **OBS Game Capture**. In OBS Studio use a scene containing only the game picture, enable the password-protected WebSocket server at local port 4455, and put that password in the recorder. Use the recorder's app audio and camera controls for independent tracks. Configure an OBS recording format of MKV or MP4 with H.264 video for browser playback after import. If the short test captures black frames, try the Game Capture source's shared-memory compatibility option. [OBS Game Capture](https://obsproject.com/kb/game-capture-source) |

Select **10-second test** or use `Ctrl+Shift+F11` after returning focus to the game. Use `Ctrl+Shift+F9` to start or stop recording and `Ctrl+Shift+F10` to add a marker. If one of the global shortcuts is in use, the local controls remain available. On stop, open the take folder and choose **Import Windows take** in Record. Select the folder with its manifest and originals. The OBS recording remains in the configured OBS output folder.

The companion uses an up-to-60 fps 1920 × 1080 capture canvas with aspect ratio preserved for Windows window and display recording. OBS uses its own picture and output settings. A take can contain a separate webcam file and WAV files for app audio and microphone. WASAPI isolates the selected process tree, so audio mixed by the game is one stream. To add music separately, mute it in the game's own capture settings before recording.

Windows capture uses fragmented MP4 for its picture. If the companion is interrupted, launch it with the same recordings folder and it will try to recover the usable media and checkpointed tracks of recent incomplete takes. A partial take has a partial manifest. For a failed picture capture, `screen.log` in the take folder has local FFmpeg diagnostics.

## Hosted configuration

Maya uses the existing `SharedAgentAi` configuration. Select a model with image input to analyze preview frames. Voice generation additionally requires `MarketingRecordingNarration__Enabled=true`, the existing `SharedRealtimeAgent` speech provider, the company Manager policy, and access to the Marketing Agent. The analysis and narration endpoints receive the inputs authorized in their respective forms.

Enable transcription and server rendering on the API process. Configure a persistent, private media volume and absolute tool paths. In a container deployment mount the volume and model inside the API container and use the container paths. The spool requires shared filesystem locking semantics. Terminating processing leaves the staged job available to resume after restart.

```powershell
$env:MarketingRecordingProcessing__EnableTranscription = 'true'
$env:MarketingRecordingProcessing__EnableRendering = 'true'
$env:MarketingRecordingProcessing__StorageRoot = 'D:\VirtualCompany\RecordProcessing'
$env:MarketingRecordingProcessing__FfmpegPath = 'C:\MediaTools\ffmpeg.exe'
$env:MarketingRecordingProcessing__FfprobePath = 'C:\MediaTools\ffprobe.exe'
$env:MarketingRecordingProcessing__WhisperModelPath = 'D:\VirtualCompany\Models\ggml-base-q5_1.bin'
```

Transcription needs a build with FFmpeg's `whisper` filter and a multilingual whisper.cpp model for English and Swedish. Rendering needs a build with `libx264`, AAC encoding, and `drawtext` with a usable sans-serif font. Use a protected volume sized for uploads, working files, and downloadable MP4s. Status and downloads are bound to the submitting user and company. Each upload is limited to 2 GiB per track and 4 GiB per job. Incomplete uploads expire after 12 hours. Completed results expire after 24 hours by default (`MarketingRecordingProcessing__RetentionHours`), and the worker removes original source copies after processing. Cancelling removes the server copy when the job stops. Local takes, originals, and edits stay available in Record. [FFmpeg filters](https://ffmpeg.org/ffmpeg-filters.html#whisper) · [Multilingual model](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-base-q5_1.bin)

## Acceptance

- Record a browser demo with tab audio on and again with sharing audio off. Add a marker, reload the workspace, and verify the take, markers, and independent track controls survive.
- Run a 10-second test and a longer 1080p60 take for Paws in Space on the RTX 5060 Ti. Check borderless window and OBS Game Capture separately. Include a camera, mic, and a visible/audio sync cue at both ends of the long take. Switch focus and change resolution during the run, then verify the resulting media and recovery state.
- Import the Windows take, mute/unmute each audio source, change the webcam position, export in 16:9 and 9:16, and confirm the source files remain independent. Check Maya's draft cuts and narration on a deployment with the corresponding providers enabled.

## Verification on 3 December 2026

| Check | Result |
| --- | --- |
| Chrome browser tab | Captured a test tab with its own audio and verified the missing-audio state on a second take. Imported a Windows take, played it, muted the app track, reloaded the draft, and exported 1920 × 1080 and 1080 × 1920 videos. Checked the Swedish heading and narrow layout. |
| Windows originals and recovery | An animated window capture survived a resize. A separate interrupted-manifest recovery rebuilt both valid media tracks and markers. A two-tone test verified process isolation. A 94-second synthetic take showed no measurable drift between its two cues, with a fixed 333 ms cue offset that includes playback startup latency. |
| Paws in Space window and borderless on RTX 5060 Ti | Captured 25 seconds of windowed gameplay and 14 seconds in a desktop-sized borderless window with independent app audio. The H.264 files were 1920 × 1080 at approximately 50 delivered frames per second. Sustained 60 fps remains open for direct capture. |
| Paws in Space hardware fullscreen | The OBS shared-memory compatibility option restored game picture on this machine. The finalized 1920 × 1080 import contained 1,003 frames at approximately 60 fps. Original app audio and picture were saved independently. |
| Release checks | Web build and self-contained x64 Windows publish succeeded. Six editor tests and 11 Marketing API tests passed. API compilation reused the unchanged migration assembly after its compiler process failed. |

Physical camera and microphone capture and live Maya provider calls remain open. The browser preview and local export remain available alongside server processing.

### Server processing

The local Chrome acceptance run imported the 1080p60 Paws in Space fullscreen recording with its original game audio and an added, independently timed test narration. On-server Whisper returned three timestamped cues. The reviewer corrected the game's name in the editable transcript and first caption, then queued a portrait render in Record. Chrome uploaded the original tracks in chunks and downloaded a 16.783-second, 1080 × 1920 H.264 MP4 with AAC audio and burned-in captions. The corrected transcript and download remained available after reload. The local API run also verified that each staged original matched its source checksum, that a partial track upload could resume, and that the download accepted byte ranges. Separate renderer checks covered landscape output, reordered cuts, webcam placement, and music ducking.
