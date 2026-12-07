# Analyzer Review: Making Dialogue Audible

*Written for the earlier VLC-based version of this app (then called AutoVLC); its findings led to the mpv rebuild.*

**Scope:** `Audio/AudioAnalyzer.cs`, `Audio/WaveformDetector.cs`, `Audio/DialogueTuner.cs`, `Audio/WavReader.cs`, plus the parts of `Vlc/VlcRunner.cs`, `Vlc/VlcConfigEditor.cs`, `Mkv/MkvTrackParser.cs` and `Tests/TestRunner.cs` that feed or consume the analyzer.
**Goal:** an app that takes any video container and fixes "the music and effects are loud, and I can't hear people talk."
**Reference material:** *Blade Runner 2099* S01E01 (E-AC-3 5.1 streaming release). Used only for local measurement. Nothing from it is distributed, and only aggregate numbers appear below.
**VLC behavior** is cited from the VLC `3.0.x` branch source (and FFmpeg `n4.4`, which VLC 3.0.x bundles as Lavc 58.134), not inferred.

---

## TL;DR

1. **On the reference episode the problem is masking, not loudness swings.** LRA is 8.6 LU, and the loudest moment in the hour is only ~8 LU above dialogue. But the music/effects bed sits within 3 dB of the dialogue (in the voice band) in **~13% of dialogue moments** after VLC's stereo downmix. A dynamic-range compressor, which is all the app currently configures, is the wrong main tool for that.
2. **The single biggest fix is a center-weighted downmix, and VLC can't do it.** On this episode it cuts buried-dialogue moments from **12.7% → 5.4%** (C 0 dB / surrounds −6 dB) or **→ 2.9%** (C +3 dB / surrounds −9 dB). VLC's mixer is hard-coded to `L + 0.707·(C + Ls)`, which puts the surrounds at the *same* level as the dialogue, and VLC's filters have no per-channel gain.
3. **The analyzer measures the wrong things.** It runs on a mono average of every channel and uses absolute dBFS thresholds. It never measures the dialogue level or the dialogue-to-bed ratio, and the test passes any profile that just turns everything up 5 dB.
4. **There's a cheap lever the app isn't using.** This E-AC-3 track carries encoder-authored *heavy* DRC words (`compr`) and dialnorm −25. VLC/FFmpeg ignore heavy DRC by default, but VLC passes `avcodec-options={heavy_compr=1}` straight to the decoder. Meanwhile the `a52-dynrng` setting the app writes is a no-op for E-AC-3 (and it already defaults to on for AC-3).
5. **End goal:** render a dialogue-enhanced track (VLC decodes → C# DSP → VLC encodes → sidecar `.mka` or added MKV track). The analyzer work in §3–4 is needed either way.

---

## 1. What the reference file looks like (full 62.5 min, English E-AC-3 5.1)

The track was decoded in full with the VLC build the app uses. Loudness follows BS.1770-4 (K-weighting, channel weights 1/1/1.41/1.41/1, LFE excluded, gating) and EBU 3342 LRA. Method details are in Appendix A.

**Dialogue detector used for these numbers** (the kind §3.1 recommends): center voice-band (300–3400 Hz) energy above its 35th percentile *and* ≥ 6 dB above the mean voice-band energy of L/R/Ls/Rs, smoothed over 1 s. It flags 43.8% of the runtime as dialogue. Its dialogue loudness (−23.1 LUFS program, −23.6 center-only) lands within ~2 dB of the encoder's own dialnorm (−25), which is a reasonable check.

| Metric | Value | Reading |
|---|---|---|
| Integrated loudness | −23.2 LUFS | Normal for streaming |
| Loudness range (LRA) | 8.6 LU (short-term p10 −29.0 / p95 −20.4) | Moderate, TV-like range. **Not** a "huge dynamics" mix. |
| Dialogue loudness (program, dialogue blocks) | −23.1 LUFS | Same as integrated, so dialogue anchors the mix |
| Max momentary / max short-term | −15.1 / −17.0 LUFS | Only **8.0 / 6.1 LU above dialogue** |
| Time with momentary > dialogue + 6 / +10 / +15 LU | 12 s / 0 s / 0 s per hour | Almost no spikes |
| Per-minute max short-term above that minute's dialogue | typically 2–6 LU | Consistent across the whole episode |
| **Dialogue-to-bed ratio (voice band), discrete 5.1, p10 / p25 / p50** | **1.4 / 6.3 / 13.5 dB** | 1 in 10 dialogue moments has the bed nearly as loud as the voice |
| Dialogue blocks where the bed ≥ center (K-weighted) | 10.4% | |
| L/R energy below 200 Hz | 76% | The fronts are mostly low-end score/rumble |
| Low bed (< 200 Hz) vs dialogue voice band, p90 | +6.9 dB | Bass loud enough to mask upward at higher playback volumes |
| LFE relative to center | −21.8 dB | Dropped by VLC's stereo downmix anyway |

**Downmix comparison:** dialogue-to-bed ratio in the 300–3400 Hz band over dialogue blocks, assuming C and the bed are uncorrelated. Because the detector requires the center to dominate, these numbers are *optimistic*: the most buried lines aren't counted.

| Stereo downmix | DBR p10 | DBR p25 | DBR p50 | Dialogue blocks with DBR < 3 dB |
|---|---|---|---|---|
| VLC `simple_channel_mixer` (= ITU Lo/Ro: C −3 dB, Ls/Rs −3 dB, LFE dropped) | 2.1 | 6.8 | 14.3 | **12.7%** |
| Center-weighted: C 0 dB, Ls/Rs −6 dB | 5.5 | 10.3 | 17.8 | **5.4%** |
| Center-weighted strong: C +3 dB, Ls/Rs −9 dB | 8.7 | 13.5 | 21.1 | **2.9%** |

**Bitstream metadata** (parsed from E-AC-3 BSI in several clusters): `acmod=7` (3/2), LFE on, **dialnorm −25**, `compre=1` with non-zero `compr` words (a heavy/"RF" DRC profile is present). The Russian AC-3 dub: dialnorm −27, `compr` present.

**What this means for the app:** a profile built on "big gap between speech and loud scenes, so compress hard" (Night mode, 10–17:1, +10 dB makeup) addresses a problem this file barely has. It also pumps the bed up between lines (§5), which *lowers* the ratio that's actually bad. The analyzer has to tell "masked" from "dynamic" files apart and respond differently.

---

## 2. Verified facts about the VLC pipeline

| # | Finding | Source |
|---|---|---|
| F1 | **`a52-dynrng` only affects AC-3 via liba52.** The `a52` decoder rejects anything but `VLC_CODEC_A52` (`modules/codec/a52.c:281`), so E-AC-3 goes to `avcodec` (also confirmed in a `-vv` log on the reference file). `a52-dynrng` already defaults to `true` (`a52.c:85`), so writing `1` is a no-op either way. | VLC 3.0.x source; log |
| F2 | **FFmpeg's (E-)AC-3 decoder defaults:** `drc_scale=1.0` (light "line" DRC applied), `heavy_compr=0` (heavy/RF profile ignored), `target_level=0` (dialnorm not applied) (`libavcodec/ac3dec_float.c:36-38`). VLC's avcodec audio module sets none of these, but forwards anything in **`avcodec-options={k=v,…}`** to `avcodec_open2` (`modules/codec/avcodec/avcodec.c:145, 313-329`). Unknown keys only produce an error-log line, so the option is safe to pass globally or per launch. | VLC + FFmpeg source |
| F3 | **User audio filters run before the downmix, at the source channel count.** `AppendFilter` creates each user filter with the *input* format, and only after all user filters does `aout_FiltersNewWithClock` convert to the output layout (`src/audio_output/filters.c:608-638`). On stereo playback of 5.1, `param_eq`, `gain` and `compressor` all process 6 channels. | VLC source |
| F4 | **The compressor's detector is linked across all channels:** per sample it takes `max(|x_ch|)` over every channel (LFE included) and applies one gain to all of them (`modules/audio_filter/compressor.c:355-358, 429`). Combined with F3, a bass hit in the LFE or a loud surround ducks the dialogue in the center, even though a stereo listener never hears the LFE. | VLC source |
| F5 | **VLC's 5.1→2.0 downmix:** `L = FL + 0.7071·(C + Ls)`, `R = FR + 0.7071·(C + Rs)`. LFE dropped, no normalization (`modules/audio_filter/channel_mixer/simple.c:86-98`). No VLC 3 filter offers per-channel gain or a custom matrix (`remap` only reroutes). | VLC source |
| F6 | **VLC's WAV muxer has a channel-mask bug.** The loop `for (i = 0; i < pi_vlc_chan_order_wg4[i]; i++)` compares the index with the channel *bit value*, so it stops before CENTER (0x1) and LFE (0x1000) (`modules/mux/wav.c:184`). The mask comes out as `0x33` (FL\|FR\|BL\|BR), and C/LFE are never reordered. The 5.1 WAV is therefore `L R Ls Rs C LFE` (confirmed spectrally on the reference file). `AudioAnalyzer.AttachSurroundMetrics` hard-codes `ch[4]`=C, `ch[5]`=LFE, which is **correct only because of this bug**. A fixed muxer would emit standard `L R C LFE Ls Rs`, and the analyzer would silently read the surrounds as C/LFE. | VLC source; measurement |
| F7 | **VLC 3's MKV demuxer ignores `LanguageIETF`** (a `-vv` log shows `mkv debug: + Unknown (LanguageIETF)`). The English track has only `LanguageIETF=en-US` and no legacy `Language`, yet the app writes `audio-language=en-US` to `vlcrc`, which can't match anything VLC reads. Write the ISO 639-2 form (`eng`) derived from the IETF tag instead. | MKV parse; VLC log; `VlcConfigEditor.BuildUpdateMap` |
| F8 | **Decoder-side downmix:** `--avcodec-options={request_channel_layout=3}` makes FFmpeg's (E-)AC-3 decoder output stereo using the stream's own Lo/Ro mix levels, and VLC's mixer drops out (log: aout input `'f32l' Stereo`, conversion Stereo→Stereo). With no mixing metadata, as on the English track here, FFmpeg falls back to C −4.5 dB / surrounds −6 dB (`ac3_parser.c:72-73`), then normalizes. On the reference episode that's **worse** than VLC's mixer: 16.3% of dialogue blocks have DBR < 3 dB, vs 12.7%. The `loro_cmixlev`/`loro_surmixlev` options can't override this in FFmpeg 4.4 (`ac3dec.c:1602` reassigns them from the bitstream every frame). The Russian AC-3 track signals C −3 / S −3, the same as VLC's mixer. **Conclusion:** honoring the container's downmix only helps when the mix engineer authored a center-heavy Lo/Ro, which is rare. It's not a substitute for the center-weighted downmix rendered by the app (§6). | FFmpeg n4.4 source; BSI parse; measurement |

---

## 3. Correctness and robustness issues in the analyzer code

Ordered by impact on the goal.

### 3.1 The mono fold-down hides dialogue (`WavReader.cs:109-130`)
`mono[i] = sum / channels` averages every channel, LFE included, and that average is all `AudioAnalyzer` and `WaveformDetector` see.
- **Surround output path** (6-channel transcode): the center (dialogue) is 1/6 of the amplitude, mixed with four bed channels and the LFE. Speech, burst and sustained-loud detection all run on that.
- **Stereo output path**: analysis runs on VLC's downmix. That's right for *verifying* what a stereo listener hears, but it throws away the best *detection* cue.

**Fix:** keep per-channel data in `WavData` and build two analysis signals.
- **5.1+:** dialogue = C, bed = L+R+Ls+Rs.
- **Stereo sources:** mid/side. Dialogue is phantom-center, so `M=(L+R)/2` carries it and `S=(L−R)/2` carries only ambience and wide music. A high voice-band M/S ratio is a cheap, robust dialogue cue.

On the reference file, the C-based detector gives a dialogue level within 2 dB of the encoder dialnorm (§1).

### 3.2 Channel order relies on a VLC bug (`AudioAnalyzer.cs:173-191`)
See F6. **Fix:** identify channels spectrally before using them. The LFE has < 1% of its energy above 200 Hz (measured 0.0% here). The center has the highest voice-band fraction (0.49 vs 0.17 for L/R here). If the checks disagree with the assumed order, mark surround diagnostics unavailable instead of reporting wrong numbers. Better still, decode at the source layout and handle the reorder yourself (§6).

### 3.3 Absolute dBFS thresholds everywhere
`WaveformDetector` uses fixed gates: −56/−54/−52 dB (speech), −24/−22 dB RMS and −9 dB peak (bursts), and a sustained-loud threshold clamped to [−24.5, −17]. `DialogueTuner.targetPreSpeech` is −31…−24 dBFS. Mastering levels vary by 10+ dB between sources (this file: dialnorm −25; typical Blu-ray AC-3: −27…−31; web rips: −14…−18 LUFS), so the same scene is classified differently depending on where it came from.
**Fix:** measure dialogue loudness first (§4.1), then define every threshold relative to it: "loud excursion = momentary > dialogue + 10 LU", "sustained loud = short-term > dialogue + 6 LU for ≥ 2 s", and so on.

### 3.4 Speech detection can't tell dialogue from rhythmic music (`WaveformDetector.cs:312-465`)
The detector accepts any 1.6 s window with 1.5–8.5 envelope peaks/s, 4–40 dB modulation and mid-range ZCR in 300–3400 Hz. Pulsing synths, percussion, footsteps and rain all qualify, and on a mono average there's nothing to reject them with.
**Fix:** require spatial evidence: center (or M) voice-band ≥ +6 dB over the bed (or S), with the syllabic modulation measured *in that channel*. Optionally add a harmonicity check (autocorrelation peak at 2.5–12.5 ms lag in voiced frames).

### 3.5 Segment statistics are averaged in the log domain (`WaveformDetector.cs:441-446`)
When windows merge, `RmsDb = 0.5 * (old + new)` averages dB values with exponential recency weighting (window k of n gets weight 2^-(n-k)). A 20 s scene's level is basically its last 2 s.
**Fix:** accumulate linear power sums and a count, and convert once at the end. Do the same for `VoicePercent` and `SubBassPercent`.

### 3.6 "Speech level" includes the music under it (`WaveformDetector.cs:433, 647`)
`SpeechFloorDb` is the 20th percentile of **full-band** window RMS, which is dialogue plus bed. The tuner then sets pre-gain from it (`AnchorFloorDb`).
**Fix:** report dialogue level from the dialogue signal (C or M, voice band), and the bed level separately for the same blocks. That gives the dialogue-to-bed ratio directly.

### 3.7 Bursts are relative to a 4-second baseline (`WaveformDetector.cs:505-509`)
`burstThr = median(slice) + 8 dB`. A window that falls inside an action scene has the action as its baseline, so nothing is found there. **Fix:** baseline = global dialogue loudness (§3.3).

### 3.8 Filters run across splice points (`WaveformDetector.cs:123-151`, `AudioAnalyzer.cs:128-139`)
Extracted windows are concatenated and the biquads keep their state across each splice. The resulting clicks can register as bursts and skew window statistics. **Fix:** reset filter state at each `SampleWindowInfo` boundary and skip the first ~20 ms. `MeasureEventSlice` creates fresh filters per event, but it still counts their start-up transient, so add a short pre-roll there.

### 3.9 Band-energy percentages are coarse (`AudioAnalyzer.cs:122-152`)
- 2nd-order bands overlap, and 150–300 Hz (male fundamentals and the "mud" that masks speech) belongs to no band.
- `VoicePercent` is relative to the sum of three overlapping bands.
- These numbers drive EQ through hard thresholds (`subExcess`, `voiceDeficit`).

**Fix:** use an FFT band spectrum per block, restricted to dialogue blocks. The EQ question is "how much bed energy is in 150–500 Hz and 2–4 kHz *while people talk*", not whole-file sub-bass share.

### 3.10 Sample peak only, from a 48 s sample (`WavReader.cs:117-125`, `VlcRunner.cs:219-229`)
The clipping guard checks **sample** peaks in **sampled** windows after up to +24 dB makeup gain. Simulating the app's sampler on the reference file: the 12 × 4 s grid covers **1.2%** of the runtime and sees a max momentary of −17.3 LUFS against a true −15.1. In Monte Carlo trials it underestimates the true max by 2.6 dB at the median and 3.8 dB at the 5th percentile (§4.3).
**Fix:** use 4× oversampled true peak, a margin derived from sampling coverage, and denser sampling.

### 3.11 Makeup gain targets whole-sample RMS (`DialogueTuner.cs:483-494`)
`ComputeAdjustedMakeupGain` aims overall sample RMS at −22…−20 dBFS, so the output level depends on which windows happened to be sampled. **Fix:** target dialogue loudness (preset, e.g. −24 LUFS for TV, −18 for laptop), limited by true-peak headroom.

### 3.12 Tests encode the wrong success criterion (`Tests/TestRunner.cs:617`)
`cWf.SpeechFloorDb > rWf.SpeechFloorDb + 5.0` passes for any profile that turns everything up 5 dB. Replace it with:
- voice-band DBR p10 improves by ≥ X dB
- excursion time (momentary > dialogue + 10 LU) drops by ≥ Y%
- true peak ≤ −1 dBTP
- dialogue loudness within ±1.5 LU of target

### 3.13 Decoder DRC is mis-targeted (`VlcConfigEditor.cs:224-231`, `DialogueTuner.cs:266`)
Per F1/F2, `EnableDynRng=true` changes nothing for any codec. The real levers are FFmpeg decoder options passed through VLC:
- `--avcodec-options={heavy_compr=1}`: applies the **encoder-authored heavy ("RF") compression profile** when the stream carries `compr` words, as this one does. This is mastering-engineer-designed night mode at zero DSP cost, and it should be the first thing tried for AC-3/E-AC-3 sources.
- `target_level=-N`: applies dialnorm toward a chosen reference.
- `drc_scale=0`: turns the default light DRC off, for purists.

**Fix:** have the analyzer read the AC-3/E-AC-3 BSI (dialnorm, `compre`/`compr` presence, `acmod`, LFE) straight from the MKV blocks it already extracts. That's a ~60-line C# bit reader; a Python prototype worked on the reference file. Then decide: if heavy DRC words exist and the user wants Night mode, use `heavy_compr=1` instead of the VLC compressor. Dialnorm also gives a free, encoder-measured dialogue-level prior to cross-check §4.1 against.

---

## 4. Measurement methodology: what the analyzer should compute

Plain C#, a few hundred lines, no dependencies.

### 4.1 Loudness per ITU-R BS.1770-4 / EBU R128
- K-weighting = two biquads per channel (high-shelf ≈ +4 dB at ~1.68 kHz, high-pass ≈ 38 Hz). Coefficients for any sample rate come from the RBJ formulas (same approach as pyloudnorm).
- Channel weights L/R/C 1.0, Ls/Rs 1.41, LFE 0.
- Momentary (400 ms), short-term (3 s), integrated (−70 LUFS abs / −10 LU rel gates), LRA (EBU Tech 3342).
- **Dialogue-gated loudness** over dialogue blocks: the anchor for every threshold and target. Cross-check against dialnorm when available.

### 4.2 Metrics that map onto the complaint, and how to choose a strategy
| Metric | Definition | Reference file |
|---|---|---|
| **Dialogue loudness** | Gated loudness of dialogue blocks (program mix) | −23.1 LUFS |
| **DBR (dialogue-to-bed)** | Per dialogue block: voice-band C (or M) minus voice-band bed (or S), *in the target downmix*. Report p10/p25/p50 and % < 3 dB. | p10 2.1 dB, 12.7% < 3 dB (VLC stereo) |
| **Excursion time** | Seconds/hour with momentary > dialogue + 6 / +10 / +15 LU | 12 / 0 / 0 s |
| **Peak over dialogue** | max momentary − dialogue loudness | 8.0 LU |
| **Low-end masking** | Bed < 200 Hz relative to dialogue voice band, p90 | +6.9 dB |
| **Bitstream DRC/dialnorm** | From BSI (AC-3/E-AC-3) | heavy `compr` present, dialnorm −25 |

Decision logic this enables:
- **Low DBR, low excursion** (the reference file): *masking* problem. Use a center-weighted downmix or center boost, bed ducking during dialogue, and a low-shelf cut on the bed. Little or no broadband compression.
- **High excursion, healthy DBR:** *dynamics* problem. Use a slow, dialogue-anchored compressor/leveler with threshold ≈ dialogue + 6 LU, plus a limiter. Or `heavy_compr=1` if the bitstream supports it.
- **Both:** combine, masking fixes first.
- **Neither:** leave it alone and say so in the UI.

### 4.3 Sampling: denser and adaptive, for the right reasons
Monte Carlo on the reference file (200 trials per row, stratified jitter):

| Sample | Dialogue-level error p5…p95 | Max-momentary underestimate p50 / p5 |
|---|---|---|
| 12 × 4 s (current) | −1.1 … +1.1 dB | −2.6 / −3.8 dB |
| 40 × 6 s | −0.5 … +0.4 dB | −0.8 / −2.1 dB |
| 120 × 6 s | −0.2 … +0.2 dB | −0.1 / −1.1 dB |

So the current sample estimates **dialogue level** fine (±1 dB). It badly **underestimates peaks**, which is exactly what the clipping guard and makeup gain depend on. Recommendations:
- **Coarse pass:** ≥ 40 windows × 6 s, stratified (one random offset per stratum, not a fixed grid). Extraction already seeks past video blocks.
- **Adaptive pass:** densify (±30 s) around the ~10 loudest and the ~10 worst-DBR coarse windows. Loud scenes cluster, so this finds the true maximum cheaply.
- Report coverage and a confidence margin, and fold the margin into the headroom calculation.
- For the render path (§6) the whole track is decoded anyway, so measure everything.

---

## 5. What VLC's filter chain can and can't do

| Limitation | Consequence |
|---|---|
| No per-channel gain, fixed downmix matrix (F5) | The center-weighted downmix that halves buried-dialogue moments on the reference file (§1) can't be expressed |
| Compressor detector is max-abs over all 6 channels, applied before the downmix (F3, F4) | LFE and surround energy, including bass the stereo listener never hears, drives gain reduction applied to the dialogue. On a bass-heavy mix (76% of L/R energy < 200 Hz here) the dialogue pumps with the score. At 10–17:1 with +10 dB makeup, the bed is pushed up between lines, which **lowers** DBR. |
| `param_eq` / `gain` apply identically to all channels | EQ meant for the bed (low-shelf cut) also thins the dialogue, and vice versa |
| No limiter. The compressor has a fixed ~40 ms lookahead (`LOOKAHEAD_SIZE` = 1920 samples, `compressor.c:55-56`), but it's a soft-knee compressor with a finite ratio, so up to +24 dB makeup can still push the output past 0 dBFS | Peak safety depends on sampled-peak headroom (§3.10) |
| `vlcrc` is global | The profile follows the user to the next movie and to music. Pass options **per launch** instead (`LaunchVlcWithMkv` already builds an argument list): `--audio-filter=…`, `--param-eq-…`, `--compressor-…`, `--avcodec-options={heavy_compr=1}`. `vlcrc` stays untouched. |

The VLC-only path can still help, in this order: (1) `heavy_compr=1` when the bitstream supports it; (2) a gentle voice-presence EQ; (3) light compression, ratio ≤ 3:1 with threshold anchored to dialogue + 6 LU, *only* when excursion time is high. It can't fix masking on 5.1 sources. That needs §6.

---

## 6. Toward the end goal: render a fixed audio track

"Take a mystery-meat container and fix it" maps best onto **producing a new audio track**, within the current constraint (VLC is the only external tool):

```
             ┌──────────────┐  6ch/2ch PCM (fl32)  ┌──────────────────────────────┐
 any file ──▶│ VLC decode   │─────────────────────▶│ C# analyzer (full pass)      │
             │ #transcode   │                      │  BS.1770, dialogue mask,     │
             └──────────────┘                      │  DBR, excursions, BSI        │
                                                   └──────────────┬───────────────┘
                                                                  │ parameters
                                                   ┌──────────────▼───────────────┐
                                                   │ C# renderer                  │
                                                   │ 1 center-weighted downmix    │
                                                   │ 2 dialogue-keyed bed duck    │
                                                   │ 3 bed low-shelf (masking)    │
                                                   │ 4 dialogue-gated leveler     │
                                                   │ 5 excursion compressor       │
                                                   │ 6 true-peak limiter          │
                                                   └──────────────┬───────────────┘
                                                                  │ WAV
                    ┌───────────────────────┐    ┌────────────────▼────────────────┐
                    │ sidecar movie.dlg.mka │◀───│ VLC encode (flac/vorbis/aac)    │
                    │ or added MKV track    │    └─────────────────────────────────┘
                    └───────────────────────┘
```

**Renderer stages** (per-sample IIR/envelope math, a few hundred lines of C#):
1. **Center-weighted downmix.** `Lo = L + g_c·C + g_s·Ls`, `Ro = R + g_c·C + g_s·Rs`, with g_c = 0…+3 dB and g_s = −6…−9 dB. Drop or attenuate the LFE. For a 5.1 target, keep the layout with a static C +3 dB and Ls/Rs/LFE −3 dB. *Measured: buried-dialogue moments 12.7% → 5.4% / 2.9%.*
2. **Dialogue-keyed bed ducking.** Sidechain = C (or M) voice-band envelope, gated by the dialogue mask. While dialogue is present and DBR < target (e.g. +10 dB), duck *only the bed* by up to 6–9 dB (attack 30–80 ms, release 300–600 ms, 10–20 ms lookahead). The voice is never touched, so it doesn't pump.
3. **Bed low-shelf during dialogue.** −3…−6 dB below ~150 Hz on the bed only, keyed like stage 2. This targets the +6.9 dB p90 low-end masking measured here.
4. **Dialogue-gated leveler.** Slow (≥ 2–5 s) gain riding toward the target dialogue loudness, adapting only during dialogue.
5. **Excursion compressor.** 2–4:1, threshold = dialogue + 6…8 LU, K-weighted detector on the downmix (not max-abs on 6 channels). Only engages on files with high excursion time.
6. **True-peak limiter.** 4× oversampled, −1 dBTP ceiling, 5 ms lookahead.
7. **Verify** with the same analyzer and show before/after DBR, excursion time, dialogue loudness and true peak.

**Delivery options**, from least to most invasive:
- **Sidecar `.mka`** next to the video. Launch VLC with `--input-slave=movie.dlg.mka` and select that track. The original is untouched and nothing big gets rewritten.
- **Remux** into a new MKV with the track added (default flag, title "Dialogue Enhanced") and the originals kept. The minimal MKV writer used for sample assembly in `MkvTrackParser` is a starting point.
- *(If the zero-dependency rule can bend)* `mkvmerge`/`ffmpeg` make delivery trivial. The C# analyzer and renderer would still be the differentiator.

**Cost on the reference file:** decoding the full track through VLC over SMB took **13.5 min** (VLC reads the whole 8.8 GB, video included). Audio is ~1% of the bytes. Extracting the audio blocks with the app's own MKV parser (which already seeks past video) into an audio-only MKA and decoding that should be much faster on network shares. Worth benchmarking before choosing.

---

## 7. Prioritized roadmap

| P | Change | Effort | Payoff |
|---|---|---|---|
| **P0** | Keep per-channel data in `WavData`. Spectral channel identification (F6). C / M-S dialogue detector (§3.1, 3.2, 3.4). | S–M | Correct dialogue detection; everything else depends on it |
| **P0** | BS.1770 loudness, dialogue-gated loudness, DBR, excursion time; masking-vs-dynamics decision logic (§4.1, 4.2) | S | Measures the actual complaint and picks the right remedy |
| **P0** | Dialogue-relative thresholds (§3.3, 3.7) | S | Works across mastering levels |
| **P0** | Fix tests and calibration success criteria (§3.11, 3.12) | S | Stops optimizing for "louder" |
| **P1** | BSI reader (dialnorm, `compr`) and `avcodec-options={heavy_compr=1}` path; drop the no-op `a52-dynrng` (§3.13) | S | Encoder-designed night mode for free on AC-3/E-AC-3 |
| **P1** | Per-launch VLC options instead of global `vlcrc` (§5) | S | No side effects on other media |
| **P1** | Gentler VLC profile when the file is masking-dominated: low ratio, dialogue-anchored threshold (§5) | XS | Stops making DBR worse on files like the reference |
| **P1** | Denser + adaptive sampling with coverage/headroom margin (§4.3) | M | Honest clipping guarantee |
| **P1** | Fix dB-domain averaging, splice transients, true peak (§3.5, 3.8, 3.10) | S | Numerical correctness |
| **P2** | C# renderer + VLC encode + sidecar `.mka` (§6) | L | Actually fixes masking in any player |
| **P3** | Remux into MKV with an added default track | M | Single-file deliverable |

---

## Appendix A: How the measurements were made

- **Decode:** VLC 3.0 (x86, the build the app finds), `--audio-track=1 --no-sout-video "--sout=#transcode{acodec=s16l,channels=6,samplerate=24000}:std{access=file,mux=wav,dst=…}"`. 24 kHz keeps the file to ~1 GB. VLC's `ugly` resampler aliases slightly above ~10 kHz, which doesn't affect voice-band or K-weighted results meaningfully.
- **Analysis:** Python + numpy, scripts kept outside the repo. 100 ms Hann-windowed FFT blocks, K-weighting magnitude response applied per bin (frequency-domain approximation of BS.1770-4), BS.1770-4 gating, EBU 3342 LRA. Downmix DBRs assume C and the bed are uncorrelated, so per-channel powers add.
- **Channel identity** was checked spectrally (LFE: 0.0% energy > 200 Hz; C: highest voice-band fraction), and explained by the VLC WAV-mux bug (F6).
- **Bitstream:** AC-3/E-AC-3 BSI parsed directly from MKV SimpleBlocks at 8 offsets across the file.
- **Sampler simulation** reproduces `MkvTrackParser.SelectSampleOffsets` timing (12 windows, margin = min(30 s, duration/12), 4 s each). The Monte Carlo jitters window starts within their strata (200 trials per configuration).
- **VLC/FFmpeg citations** are to the `videolan/vlc` `3.0.x` branch and FFmpeg `n4.4` on GitHub.

---

## Addendum (2026-12-06): rebuilt on mpv; corrections from the rebuild

**Correction to §1.** The numbers in §1 were measured on **VLC's** decode. VLC (FFmpeg 4.4 inside) applies the stream's line-mode Dolby DRC by default (`drc_scale=1`, F2). mpv **disables** it by default (`--ad-lavc-ac3drc=0`, confirmed with `mpv --list-options`). The same episode decoded by mpv and measured by the new C# analyzer over the full file reads:

| Decode | Integrated | LRA | Loudest moment over dialogue | Time > dialogue + 6 LU |
|---|---|---|---|---|
| VLC 3.0 (line DRC on) | −23.2 LUFS | 8.6 LU | +8.0 LU | 12 s/h |
| mpv default (DRC off), full file | −20.2 LUFS | 16.7 LU | +15.6 LU | 259 s/h |
| mpv, 36 × 6 s sample | −20.0 LUFS | 16.2 LU | +15.4 LU | — |

The sampled and full-file mpv numbers agree, so the sampler isn't biased. The episode is therefore **both** masked and dynamic without decoder DRC. "Not a dynamics problem" was only true inside VLC. Open question: in loud scenes VLC's output is 5–12 dB lower than mpv's, while mpv's own `--ad-lavc-ac3drc=1` cuts only about 2 dB there. The extra VLC attenuation is unexplained.

**New verified facts**
- **FFmpeg bug:** current FFmpeg (`master`, mpv's libavcodec 63) ignores `heavy_compr` for **E-AC-3**. `ff_eac3_parse_header` never copies `compression_exists` into the decoder context (eac3dec.c ~335; AC-3 does this at ac3dec.c:236). Measured: `heavy_compr=1` gives bit-identical output, while `target_level` does take effect. Workaround in the app: read the `compr` words and apply them as a time-stamped gain track.
- The heavy words on this episode span −8.5 … +6.0 dB (mean −0.4).
  - Measured on the sample, heavy DRC takes LRA from 16.5 to 13.7 LU and the loudest moment over dialogue from +17.7 to +12.3 LU.
  - Line mode helps less here (< 1 LU on the sample). The app measures both and offers the better one.
- mpv's default 5.1 → stereo downmix overshoots full scale on this episode (sample true peak **+2.6 dBTP**).
- The centre-weighted downmix chosen for the sample (C +3 dB, surrounds −9 dB) reduces estimated buried dialogue from 26.2% to 8.8% (the relaxed dialogue detector finds more dialogue blocks than §1's stricter one).

**Measured end-to-end result on the sample** (stereo, all three fixes, dialogue target −24 LUFS): dialogue −21.9 → −24.0 LUFS; loudest moment over dialogue +17.7 → +7.6 LU; time above dialogue + 6 LU 258 → 52 s/h; true peak +2.6 → −6.4 dBTP.

Implementation status: §3/§4 P0 items and the §6 renderer idea are implemented **as live mpv filter graphs** instead of a rendered sidecar track. See `README.md` and `MPV_REBUILD_STATUS.md`.
