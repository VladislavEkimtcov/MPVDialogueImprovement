# mpv rebuild: status

**Pre-rebuild VLC app (AutoVLC):** kept as a local backup, not in this repo.
**mpv (portable, per-user, no admin):** `%LOCALAPPDATA%\Programs\mpv\` (shinchiro 2026-12-04, mpv v0.42).
The winget installer was cancelled because it stopped at a UAC prompt overnight.

## State: builds, all 13 tests pass, GUI verified
- `build.ps1 -RunTests`: app builds (`bin\MPVDialogueImprovement.exe`), **13/13 tests pass**, including the Episode 1 end-to-end run (~85 s).
- GUI driven through UI Automation on Episode 1, English track:
  - Analyze completes in ~2 min.
  - Option #1 "Encoder night mode (Dolby heavy DRC)" is ranked first and pre-selected; smart downmix and smart compression are also recommended.
  - Before/after panels populate.
  - Play was **not** clicked, to avoid starting audible playback unattended.

| Measured on the 36 × 6 s sample (stereo) | Plain mpv | All three fixes, target −24 |
|---|---|---|
| Dialogue level | −21.9 LUFS | −24.0 LUFS |
| Loudness range | 16.5 LU | 14.4 LU |
| Loudest moment over dialogue | +17.7 LU | +7.6 LU |
| Time > dialogue + 6 LU | 258 s/h | 52 s/h |
| True peak | +2.6 dBTP | −6.4 dBTP |
| Buried dialogue (est.) | 26.2 % | 8.8 % |

## Files
- `Audio/Dsp.cs`, `WavStream.cs`, `DialogueAnalyzer.cs`, `Ac3Bitstream.cs`, `ProcessingPlan.cs`, `WindowsAudioProbe.cs`
- `Mkv/MkvBlockScanner.cs`, `Mpv/MpvLocator.cs`, `Mpv/MpvRunner.cs`, `Engine/AnalysisSession.cs`
- `MainWindow.xaml(.cs)` rewritten; `MPVDialogueImprovement.csproj` and `build.ps1` updated.
- `Vlc/*` and the old analyzer files were removed (kept in the backup).

## Known gaps / next steps
1. **E-AC-3 heavy DRC needs the whole track's gain words.** Measured on Episode 1 over the share: a sequential scan took 763 s, the parallel 8-reader scan 534 s. SMB read-ahead effectively pulls the whole 8.8 GB (~16.5 MB/s), so no scan of a network file can be fast.
   Mitigation in place:
   - the scan starts **in the background right after Analyze** (progress shows next to the options) and is cached per file in `%LOCALAPPDATA%\MPVDialogueImprovement\cache`;
   - if Play is clicked before it's done, the app asks whether to play **now with the stream's line-mode Dolby DRC** (instant) or wait.
   
   A possible next step: a just-in-time feeder over mpv IPC (`af-command`) that reads gain words a few seconds ahead of playback, so heavy DRC works with no prescan.
2. Unexplained: in loud scenes VLC's decode is 5–12 dB quieter than mpv with `--ad-lavc-ac3drc=1` (see the `ANALYZER_REVIEW.md` addendum).
3. Not yet tried by a human: actual listening, 5.1 output on real 5.1 speakers, and non-MKV containers in the GUI. Those paths are covered by unit tests and mpv render tests, not by the GUI.
