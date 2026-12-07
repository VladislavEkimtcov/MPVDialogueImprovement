# MPV Dialogue Improvement

Windows WPF utility (.NET Framework 4.8, no NuGet dependencies) that fixes the "loud music/effects, can't hear people talk" problem.
It analyzes a video's audio track, then plays it in **mpv** with fixes measured for that file.
(Formerly AutoVLC, a VLC-config tool. See `ANALYZER_REVIEW.md` for why VLC was dropped.)

## Requirements
- mpv for Windows. The app finds it on PATH, in `%LOCALAPPDATA%\Programs\mpv`, WinGet links, scoop, chocolatey, `Program Files`, or a path you pick with **Locate mpv...**.
  Portable install without admin: extract a [shinchiro build](https://github.com/shinchiro/mpv-winbuild-cmake/releases) to `%LOCALAPPDATA%\Programs\mpv`.
- The in-box .NET Framework 4.8 toolchain to build.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -RunTests
```

## How it works
1. **Inspect.** Matroska is parsed natively; any other container is probed through mpv (Lua `track-list` dump).
2. **Sample.** It takes 36 × 6 s stratified windows. For MKV, audio blocks are extracted directly and video payloads are never read; other containers use an mpv EDL. mpv decodes the windows to float WAV at the native channel layout.
3. **Analyze** (`Audio/DialogueAnalyzer.cs`):
   - BS.1770-4 loudness: momentary, short-term, integrated, LRA, true peak.
   - Dialogue detection: speech-band dominance of the centre channel (or stereo mid over side, or mono) plus syllabic modulation.
   - Dialogue loudness and dialogue-to-bed ratio (DBR) under any downmix.
   - Excursions above the dialogue level, and low-end masking.
4. **Dolby metadata** (`Audio/Ac3Bitstream.cs`): AC-3/E-AC-3 dialnorm, heavy-DRC (`compr`) words, and Lo/Ro downmix levels, read straight from the bitstream.
5. **Suggest** (`Audio/ProcessingPlan.cs`). Ranked options, with recommended ones pre-selected:
   1. **Encoder night mode (Dolby DRC)**: offered first whenever the stream carries it. The app renders both the line-mode profile (`--ad-lavc-ac3drc=1`, which mpv disables by default) and the heavy/RF profile, and picks whichever measures better.
      Heavy on AC-3 uses `heavy_compr=1`. Heavy on **E-AC-3** uses a time-stamped gain track (`asendcmd` → `volume`), because current FFmpeg ignores `heavy_compr` for E-AC-3.
   2. **Smart downmix**:
      - centre-weighted fold-down (centre 0…+3 dB, surrounds −6…−9 dB, LFE dropped);
      - music/effects ducked by a sidechain keyed on the centre's speech band;
      - stereo sources get a mid/side "centre focus" instead;
      - a 5.1 output gets a "smart centre" lift.
   3. **Smart compression**: 2–3:1 only above dialogue + 6 LU, then the level is brought to the chosen dialogue target, followed by a −1 dBTP limiter.
6. **Verify.** The same sample is rendered through plain mpv (baseline) and through the selected plan. Both are re-measured on identical dialogue blocks, and the level gain is corrected in a closed loop toward the dialogue target (TV −24 / night −20 / laptop −16 LUFS).
7. **Play.** mpv is launched on the original file with the plan as command-line options (`--af=lavfi=graph=%len%...`, decoder options). Nothing global is written: no `mpv.conf` edits.
   **Copy mpv command** puts the exact command on the clipboard.

For E-AC-3 heavy DRC, the first Play reads the whole track's gain words (audio blocks only) and caches them in `%LOCALAPPDATA%\MPVDialogueImprovement\cache`.

## Debug helpers
```
obj\MPVDialogueImprovementTests.exe --analyze-wav <file.wav>      # full analysis of any WAV as one window
obj\MPVDialogueImprovementTests.exe --scan-drc <file.mkv> <track#> # time a full-file Dolby gain-track scan
```

The optional end-to-end test runs when `MPVDI_REFERENCE_MEDIA` points to an MKV with an English E-AC-3 5.1 track:
```powershell
$env:MPVDI_REFERENCE_MEDIA = "D:\Videos\some-episode.mkv"
.\build.ps1 -RunTests
```
