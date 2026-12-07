using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MPVDialogueImprovement.Audio
{
    public enum OutputLayout
    {
        Stereo,
        Surround51
    }

    public enum ProcessingOptionKind
    {
        HeavyDrc,
        SmartDownmix,
        SmartCompression
    }

    /// <summary>
    /// Which encoder-authored Dolby DRC profile to apply.
    /// Line = the stream's standard dynrng words (FFmpeg/VLC default; mpv turns it off with ad-lavc-ac3drc=0).
    /// Heavy = the "RF mode" compr words (FFmpeg heavy_compr, broken for E-AC-3, hence the gain-track workaround).
    /// </summary>
    public enum DolbyDrcMode
    {
        Line,
        Heavy
    }

    public sealed class SmartDownmixSettings
    {
        public double CenterGainDb { get; set; }
        public double SurroundGainDb { get; set; }
        public double LfeGainDb { get; set; }
        public double DuckDepthDb { get; set; }
        public double DuckThresholdDbfs { get; set; }
        public double DuckRatio { get; set; }
        public double DuckAttackMs { get; set; }
        public double DuckReleaseMs { get; set; }
    }

    public sealed class SmartCompressionSettings
    {
        /// <summary>Dialogue loudness (LUFS) of the decoded output before any downmix change; NaN = use ThresholdDbfs as is.</summary>
        public double DialogueRefLufs { get; set; }
        public double AboveDialogueLu { get; set; }
        public double ThresholdDbfs { get; set; }
        public double Ratio { get; set; }
        public double AttackMs { get; set; }
        public double ReleaseMs { get; set; }
        public double KneeDb { get; set; }
    }

    /// <summary>A concrete, renderable processing choice for one track.</summary>
    public sealed class ProcessingPlan
    {
        /// <summary>Apply the encoder's Dolby DRC (mode chosen by DrcMode).</summary>
        public bool UseHeavyDrc { get; set; }
        public DolbyDrcMode DrcMode { get; set; }
        public bool UseSmartDownmix { get; set; }
        public bool UseSmartCompression { get; set; }
        public double LevelGainDb { get; set; }
        public double LimiterCeilingDb { get; set; }
        public OutputLayout Output { get; set; }
        public DialogueSource Source { get; set; }
        public SpeakerRole[] SourceRoles { get; set; }
        public DolbyMetadataProfile Dolby { get; set; }
        public SmartDownmixSettings Downmix { get; set; }
        public SmartCompressionSettings Compression { get; set; }

        public ProcessingPlan()
        {
            LimiterCeilingDb = -1.0;
            DrcMode = DolbyDrcMode.Heavy;
        }

        public bool IsPassthrough
        {
            get { return !UseHeavyDrc && !UseSmartDownmix && !UseSmartCompression && Math.Abs(LevelGainDb) < 0.05; }
        }

        /// <summary>Heavy DRC through the FFmpeg decoder option works for AC-3 only; E-AC-3 needs the gain-track workaround.</summary>
        public bool HeavyDrcViaDecoder
        {
            get { return UseHeavyDrc && DrcMode == DolbyDrcMode.Heavy && Dolby != null && !Dolby.IsEac3; }
        }

        public bool HeavyDrcViaGainTrack
        {
            get { return UseHeavyDrc && DrcMode == DolbyDrcMode.Heavy && Dolby != null && Dolby.IsEac3; }
        }

        public bool LineDrc
        {
            get { return UseHeavyDrc && DrcMode == DolbyDrcMode.Line; }
        }

        /// <summary>True when the decoder must see the original bitstream (decoder-side DRC).</summary>
        public bool NeedsBitstream
        {
            get { return HeavyDrcViaDecoder || LineDrc; }
        }

        public ProcessingPlan Clone()
        {
            ProcessingPlan p = (ProcessingPlan)MemberwiseClone();
            return p;
        }

        public string Describe()
        {
            List<string> parts = new List<string>();
            if (UseHeavyDrc)
            {
                parts.Add(DrcMode == DolbyDrcMode.Line ? "encoder DRC (Dolby line mode)" : (HeavyDrcViaGainTrack ? "encoder heavy DRC (gain track)" : "encoder heavy DRC"));
            }
            if (UseSmartDownmix && Downmix != null)
            {
                parts.Add(string.Format(CultureInfo.InvariantCulture,
                    Source == DialogueSource.MidSide ? "center focus (mid {0:+0.0;-0.0;0} dB, side {1:+0.0;-0.0;0} dB, duck {2:0} dB)" : "smart downmix (C {0:+0.0;-0.0;0} dB, surr {1:+0.0;-0.0;0} dB, duck {2:0} dB)",
                    Downmix.CenterGainDb, Downmix.SurroundGainDb, Downmix.DuckDepthDb));
            }
            if (UseSmartCompression && Compression != null)
            {
                parts.Add(string.Format(CultureInfo.InvariantCulture, "smart compression ({0:0.#}:1 above {1:0.0} dBFS)", Compression.Ratio, MpvFilterBuilder.EffectiveCompressionThreshold(this)));
            }
            if (Math.Abs(LevelGainDb) >= 0.05) parts.Add(string.Format(CultureInfo.InvariantCulture, "level {0:+0.0;-0.0} dB", LevelGainDb));
            if (parts.Count == 0) return "no processing";
            return string.Join(", ", parts.ToArray()) + string.Format(CultureInfo.InvariantCulture, ", limiter {0:0.0} dBTP", LimiterCeilingDb);
        }
    }

    /// <summary>Measured (rendered) loudness of the sample without DRC, with line-mode DRC and with heavy DRC.</summary>
    public sealed class DrcMeasurements
    {
        public LoudnessSummary Baseline { get; set; }
        public LoudnessSummary Line { get; set; }
        public LoudnessSummary Heavy { get; set; }
        public bool HeavyPossible { get; set; }
        public string HeavyUnavailableReason { get; set; }
    }

    public sealed class OptionSuggestion
    {
        public ProcessingOptionKind Kind { get; set; }
        public bool Available { get; set; }
        public bool Recommended { get; set; }
        public int Rank { get; set; }
        public string Title { get; set; }
        public string Reason { get; set; }
        public string Prediction { get; set; }
    }

    /// <summary>
    /// Turns analysis + bitstream metadata into ranked options and a default plan.
    /// Heavy DRC is offered first whenever the bitstream carries it.
    /// </summary>
    public static class PlanAdvisor
    {
        public static List<OptionSuggestion> Suggest(DialogueAnalysis a, DolbyMetadataProfile dolby, OutputLayout output, out ProcessingPlan plan)
        {
            return Suggest(a, dolby, output, null, out plan);
        }

        public static List<OptionSuggestion> Suggest(DialogueAnalysis a, DolbyMetadataProfile dolby, OutputLayout output, DrcMeasurements drcM, out ProcessingPlan plan)
        {
            plan = new ProcessingPlan();
            plan.Output = output;
            plan.Source = a.Source;
            plan.SourceRoles = a.Roles;
            plan.Dolby = dolby;
            bool stereoOut = output == OutputLayout.Stereo;
            LoudnessSummary L = a.Loudness;
            List<OptionSuggestion> list = new List<OptionSuggestion>();

            // 1. Heavy DRC.
            OptionSuggestion drc = new OptionSuggestion();
            drc.Kind = ProcessingOptionKind.HeavyDrc;
            drc.Title = "Encoder night mode (Dolby DRC)";
            LoudnessSummary afterDrc = null;
            LoudnessSummary baseRef = drcM != null && drcM.Baseline != null ? drcM.Baseline : L;
            bool heavyWords = dolby != null && dolby.HeavyDrcDetected && (drcM == null || drcM.HeavyPossible);
            LoudnessSummary heavySum = drcM != null && drcM.Heavy != null ? drcM.Heavy
                : (heavyWords && dolby.GainTrack.Count > 0 ? a.SimulateBlockGain(dolby.GainPerBlock(a)) : null);
            bool heavyOk = heavyWords && heavySum != null && Improves(baseRef, heavySum);
            if (heavyWords && heavySum == null) heavyOk = true;
            LoudnessSummary lineSum = drcM != null ? drcM.Line : null;
            bool lineOk = lineSum != null && Improves(baseRef, lineSum);
            if (heavyOk || lineOk)
            {
                bool useLine = lineOk && (!heavyOk || (heavySum != null && lineSum.PeakOverDialogueLu < heavySum.PeakOverDialogueLu - 0.5));
                plan.DrcMode = useLine ? DolbyDrcMode.Line : DolbyDrcMode.Heavy;
                afterDrc = useLine ? lineSum : heavySum;
                drc.Available = true;
                drc.Recommended = true;
                drc.Title = useLine ? "Encoder night mode (Dolby line-mode DRC)" : "Encoder night mode (Dolby heavy DRC)";
                drc.Reason = useLine
                    ? string.Format(CultureInfo.InvariantCulture,
                        "Detected: the {0} stream carries the mix engineer's dynamic-range profile. mpv ignores it by default (VLC applies it). Zero-guesswork, mastering-grade.{1}",
                        dolby.Codec, heavyOk ? " (Heavy profile also present but measured weaker.)" : string.Empty)
                    : string.Format(CultureInfo.InvariantCulture,
                        "Detected in the {0} bitstream: the mix engineer's heavy (RF/night) compression profile ({1:+0.0;-0.0} .. {2:+0.0;-0.0} dB).{3}",
                        dolby.Codec, dolby.ComprMinDb, dolby.ComprMaxDb,
                        dolby.IsEac3 ? " Applied as a gain track (FFmpeg's heavy_compr is broken for E-AC-3)." : string.Empty);
                if (afterDrc != null)
                {
                    drc.Prediction = string.Format(CultureInfo.InvariantCulture,
                        "{0}: loudness range {1:0.0} -> {2:0.0} LU, loudest moment over dialogue {3:+0.0} -> {4:+0.0} LU",
                        drcM != null && (useLine || drcM.Heavy != null) ? "Measured" : "Predicted",
                        baseRef.LoudnessRangeLu, afterDrc.LoudnessRangeLu, baseRef.PeakOverDialogueLu, afterDrc.PeakOverDialogueLu);
                }
            }
            else
            {
                drc.Available = false;
                if (dolby == null || dolby.Frames == 0)
                {
                    drc.Reason = "Not available: track is not AC-3/E-AC-3 (or its metadata is unreadable in this container).";
                }
                else if (dolby.HeavyDrcDetected && drcM != null && !drcM.HeavyPossible && !string.IsNullOrEmpty(drcM.HeavyUnavailableReason))
                {
                    drc.Reason = "Not available: " + drcM.HeavyUnavailableReason;
                }
                else
                {
                    drc.Reason = "Not useful: the stream's DRC profiles barely change this mix (" + dolby.Describe() + ").";
                }
            }
            list.Add(drc);

            // 2. Smart downmix / center focus.
            OptionSuggestion dmx = new OptionSuggestion();
            dmx.Kind = ProcessingOptionKind.SmartDownmix;
            DbrStats baseline = a.BaselineDbr(stereoOut);
            if (a.Source == DialogueSource.Mono)
            {
                dmx.Title = "Smart downmix";
                dmx.Available = false;
                dmx.Reason = "Not available: mono source has nothing to rebalance.";
            }
            else if (!a.DialogueFound)
            {
                dmx.Title = a.Source == DialogueSource.MidSide ? "Center focus (mid/side)" : "Smart downmix";
                dmx.Available = true;
                dmx.Reason = "Little dialogue found in the sampled windows, so the benefit cannot be predicted.";
                plan.Downmix = DefaultDownmix(a, stereoOut, 5.0);
            }
            else
            {
                dmx.Available = true;
                dmx.Title = a.Source == DialogueSource.MidSide ? "Center focus (mid/side)" : (stereoOut ? "Smart downmix (center-weighted + ducking)" : "Smart center (5.1 dialogue lift + ducking)");
                SmartDownmixSettings best = null;
                DbrStats bestStats = null;
                double[][] candidates = a.Source == DialogueSource.MidSide
                    ? new double[][] { new double[] { 1.5, -3.0 }, new double[] { 2.0, -5.0 }, new double[] { 3.0, -7.0 } }
                    : (stereoOut
                        ? new double[][] { new double[] { 0.0, -6.0 }, new double[] { 1.5, -7.5 }, new double[] { 3.0, -9.0 } }
                        : new double[][] { new double[] { 2.0, -2.0 }, new double[] { 3.0, -3.0 }, new double[] { 4.0, -4.5 } });
                foreach (double[] c in candidates)
                {
                    DbrStats st = a.EstimateDbr(Lin(c[0]), Lin(c[1]), 0.0, stereoOut);
                    SmartDownmixSettings s = DefaultDownmix(a, stereoOut, 0);
                    s.CenterGainDb = c[0];
                    s.SurroundGainDb = c[1];
                    best = s;
                    bestStats = st;
                    if (st.BuriedPercent <= 5.0 && st.P10 >= 4.0) break;
                }
                best.DuckDepthDb = baseline.BuriedPercent > 10.0 ? 8.0 : (baseline.BuriedPercent > 4.0 ? 6.0 : 4.0);
                best.DuckThresholdDbfs = a.DialogueKeyDbfs - best.DuckDepthDb / (1.0 - 1.0 / best.DuckRatio);
                plan.Downmix = best;
                dmx.Recommended = baseline.BuriedPercent > 5.0 || baseline.P10 < 4.0;
                dmx.Reason = string.Format(CultureInfo.InvariantCulture,
                    "Speech-to-bed ratio today: p10 {0:0.0} dB, {1:0.0}% of dialogue nearly buried (< 3 dB above music/effects){2}.",
                    baseline.P10, baseline.BuriedPercent,
                    a.Source == DialogueSource.CenterChannel && stereoOut ? " with a standard downmix" : string.Empty);
                dmx.Prediction = string.Format(CultureInfo.InvariantCulture,
                    "{0}: buried {1:0.0}% -> {2:0.0}%, p10 {3:0.0} -> {4:0.0} dB, plus up to {5:0} dB music/effects ducking while people talk",
                    a.Source == DialogueSource.MidSide
                        ? string.Format(CultureInfo.InvariantCulture, "mid {0:+0.0;-0.0;0} dB / side {1:+0.0;-0.0;0} dB", best.CenterGainDb, best.SurroundGainDb)
                        : string.Format(CultureInfo.InvariantCulture, "C {0:+0.0;-0.0;0} dB / surround {1:+0.0;-0.0;0} dB", best.CenterGainDb, best.SurroundGainDb),
                    baseline.BuriedPercent, bestStats.BuriedPercent, baseline.P10, bestStats.P10, best.DuckDepthDb);
            }
            list.Add(dmx);

            // 3. Smart compression.
            OptionSuggestion cmp = new OptionSuggestion();
            cmp.Kind = ProcessingOptionKind.SmartCompression;
            cmp.Title = "Smart compression (dialogue-anchored)";
            cmp.Available = true;
            LoudnessSummary ref2 = afterDrc ?? baseRef;
            bool loud = ref2.Excursion10SecPerHour > 30.0 || ref2.PeakOverDialogueLu > 12.0 || ref2.LoudnessRangeLu > 14.0;
            bool moderate = ref2.Excursion6SecPerHour > 120.0 || ref2.PeakOverDialogueLu > 9.0;
            SmartCompressionSettings cs = new SmartCompressionSettings();
            cs.Ratio = loud ? 3.0 : 2.0;
            cs.DialogueRefLufs = ref2.DialogueLufs;
            cs.AboveDialogueLu = 6.0;
            cs.ThresholdDbfs = ref2.DialogueLufs + 0.7 + cs.AboveDialogueLu;
            cs.AttackMs = 15.0;
            cs.ReleaseMs = 300.0;
            cs.KneeDb = 4.0;
            plan.Compression = cs;
            cmp.Recommended = loud || (moderate && !(dolby != null && dolby.HeavyDrcDetected));
            cmp.Reason = string.Format(CultureInfo.InvariantCulture,
                "Loud moments: {0:0} s/hour more than 10 LU over dialogue, loudest {1:+0.0} LU over dialogue, loudness range {2:0.0} LU{3}.",
                ref2.Excursion10SecPerHour, ref2.PeakOverDialogueLu, ref2.LoudnessRangeLu,
                afterDrc != null ? " (after heavy DRC)" : string.Empty);
            cmp.Prediction = cmp.Recommended
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.#}:1 only above dialogue + 6 LU; quiet speech is left alone", cs.Ratio)
                : "Mix is already controlled; compression would mostly cost punch.";
            list.Add(cmp);

            int rank = 1;
            foreach (OptionSuggestion s in list) s.Rank = rank++;
            plan.UseHeavyDrc = drc.Recommended;
            plan.UseSmartDownmix = dmx.Recommended && dmx.Available;
            plan.UseSmartCompression = cmp.Recommended;
            return list;
        }

        private static bool Improves(LoudnessSummary before, LoudnessSummary after)
        {
            return before.LoudnessRangeLu - after.LoudnessRangeLu >= 1.0 || before.PeakOverDialogueLu - after.PeakOverDialogueLu >= 1.0;
        }

        private static SmartDownmixSettings DefaultDownmix(DialogueAnalysis a, bool stereoOut, double duck)
        {
            SmartDownmixSettings s = new SmartDownmixSettings();
            if (a.Source == DialogueSource.MidSide)
            {
                s.CenterGainDb = 1.5;
                s.SurroundGainDb = -3.0;
            }
            else if (stereoOut)
            {
                s.CenterGainDb = 0.0;
                s.SurroundGainDb = -6.0;
            }
            else
            {
                s.CenterGainDb = 3.0;
                s.SurroundGainDb = -3.0;
            }
            s.LfeGainDb = stereoOut ? double.NegativeInfinity : -3.0;
            s.DuckDepthDb = duck;
            s.DuckRatio = 2.5;
            s.DuckAttackMs = 40.0;
            s.DuckReleaseMs = 450.0;
            s.DuckThresholdDbfs = a.DialogueKeyDbfs - duck / (1.0 - 1.0 / s.DuckRatio);
            return s;
        }

        internal static double Lin(double db)
        {
            return double.IsNegativeInfinity(db) ? 0.0 : Math.Pow(10.0, db / 20.0);
        }
    }

    /// <summary>Builds the FFmpeg filter graph (for mpv --af=lavfi) and mpv decoder options for a plan.</summary>
    public static class MpvFilterBuilder
    {
        public const string DrcCommandFileName = "mpvdi_drc.cmd";

        public static string BuildGraph(ProcessingPlan p)
        {
            if (p.IsPassthrough && !p.UseHeavyDrc) return null;
            List<string> chain = new List<string>();
            StringBuilder g = new StringBuilder();

            if (p.HeavyDrcViaGainTrack)
            {
                g.Append("asendcmd=f=").Append(DrcCommandFileName).Append(",volume@drc=volume=1:precision=float,");
            }

            bool stereoOut = p.Output == OutputLayout.Stereo;
            if (p.UseSmartDownmix && p.Downmix != null && p.Source != DialogueSource.Mono)
            {
                g.Append(DownmixGraph(p, stereoOut));
            }
            else
            {
                g.Append("anull");
            }

            if (p.UseSmartCompression && p.Compression != null)
            {
                SmartCompressionSettings c = p.Compression;
                double thr = EffectiveCompressionThreshold(p);
                g.AppendFormat(CultureInfo.InvariantCulture,
                    ",acompressor=threshold={0:0.######}:ratio={1:0.##}:attack={2:0.#}:release={3:0.#}:knee={4:0.##}:detection=rms:link=maximum",
                    Clamp(PlanAdvisor.Lin(thr), 0.000976563, 1.0), c.Ratio, c.AttackMs, c.ReleaseMs, Clamp(Math.Pow(10.0, c.KneeDb / 20.0), 1.0, 8.0));
            }
            if (Math.Abs(p.LevelGainDb) >= 0.05)
            {
                g.AppendFormat(CultureInfo.InvariantCulture, ",volume={0:0.##}dB:precision=float", p.LevelGainDb);
            }
            g.AppendFormat(CultureInfo.InvariantCulture, ",alimiter=limit={0:0.####}:attack=5:release=50:level=0", PlanAdvisor.Lin(p.LimiterCeilingDb));
            return g.ToString();
        }

        private static string DownmixGraph(ProcessingPlan p, bool stereoOut)
        {
            SmartDownmixSettings d = p.Downmix;
            SpeakerRole[] roles = p.SourceRoles;
            double gc = PlanAdvisor.Lin(d.CenterGainDb);
            double gs = PlanAdvisor.Lin(d.SurroundGainDb);
            double gl = PlanAdvisor.Lin(d.LfeGainDb);
            string duck = string.Format(CultureInfo.InvariantCulture,
                "sidechaincompress=threshold={0:0.######}:ratio={1:0.##}:attack={2:0.#}:release={3:0.#}:knee=2.8",
                Clamp(PlanAdvisor.Lin(d.DuckThresholdDbfs), 0.000976563, 1.0), d.DuckRatio, d.DuckAttackMs, d.DuckReleaseMs);
            StringBuilder g = new StringBuilder();

            if (p.Source == DialogueSource.MidSide)
            {
                int l = Find(roles, SpeakerRole.FrontLeft, 0), r = Find(roles, SpeakerRole.FrontRight, 1);
                double hm = 0.5 * gc, hs = 0.5 * gs;
                g.Append("asplit=3[am][as][ak];");
                g.AppendFormat(CultureInfo.InvariantCulture, "[am]pan=stereo|c0={0:0.####}*c{1}+{0:0.####}*c{2}|c1={0:0.####}*c{1}+{0:0.####}*c{2}[amid];", hm, l, r);
                g.AppendFormat(CultureInfo.InvariantCulture, "[as]pan=stereo|c0={0:0.####}*c{1}-{0:0.####}*c{2}|c1={0:0.####}*c{2}-{0:0.####}*c{1}[aside];", hs, l, r);
                g.AppendFormat(CultureInfo.InvariantCulture, "[ak]pan=mono|c0=0.5*c{0}+0.5*c{1},highpass=f=300,lowpass=f=3400[akey];", l, r);
                g.Append("[aside][akey]").Append(duck).Append("[aduck];");
                g.Append("[amid][aduck]amix=inputs=2:normalize=0");
                return g.ToString();
            }

            int ci = Find(roles, SpeakerRole.FrontCenter, -1);
            string outLayout = stereoOut ? "stereo" : "5.1";
            StringBuilder dlg = new StringBuilder();
            StringBuilder bed = new StringBuilder();
            if (stereoOut)
            {
                dlg.AppendFormat(CultureInfo.InvariantCulture, "pan=stereo|c0={0:0.####}*c{1}|c1={0:0.####}*c{1}", gc, ci);
                List<string> left = new List<string>(), right = new List<string>();
                for (int c = 0; c < roles.Length; c++)
                {
                    SpeakerRole r = roles[c];
                    if (c == ci) continue;
                    double gain = r == SpeakerRole.Lfe ? gl : (DialogueAnalysis.IsSurround(r) ? gs : 1.0);
                    if (gain <= 0.0) continue;
                    string term = string.Format(CultureInfo.InvariantCulture, "{0:0.####}*c{1}", gain, c);
                    if (IsLeft(r)) left.Add(term);
                    else if (IsRight(r)) right.Add(term);
                    else { left.Add(string.Format(CultureInfo.InvariantCulture, "{0:0.####}*c{1}", gain * 0.7071, c)); right.Add(string.Format(CultureInfo.InvariantCulture, "{0:0.####}*c{1}", gain * 0.7071, c)); }
                }
                bed.AppendFormat("pan=stereo|c0={0}|c1={1}", string.Join("+", left.ToArray()), string.Join("+", right.ToArray()));
            }
            else
            {
                // 5.1 out: FL FR FC LFE BL BR; surrounds (back or side) folded into BL/BR.
                dlg.AppendFormat(CultureInfo.InvariantCulture, "pan=5.1|c2={0:0.####}*c{1}", gc, ci);
                List<string> fl = new List<string>(), fr = new List<string>(), lfe = new List<string>(), bl = new List<string>(), br = new List<string>();
                for (int c = 0; c < roles.Length; c++)
                {
                    SpeakerRole r = roles[c];
                    if (c == ci) continue;
                    if (r == SpeakerRole.Lfe) { if (gl > 0) lfe.Add(string.Format(CultureInfo.InvariantCulture, "{0:0.####}*c{1}", gl, c)); continue; }
                    bool sur = DialogueAnalysis.IsSurround(r);
                    string term = string.Format(CultureInfo.InvariantCulture, "{0:0.####}*c{1}", sur ? gs : 1.0, c);
                    if (sur) { if (IsLeft(r)) bl.Add(term); else br.Add(term); }
                    else if (IsLeft(r)) fl.Add(term);
                    else fr.Add(term);
                }
                bed.Append("pan=5.1");
                AppendPan(bed, 0, fl); AppendPan(bed, 1, fr); AppendPan(bed, 3, lfe); AppendPan(bed, 4, bl); AppendPan(bed, 5, br);
            }

            g.Append("asplit=3[ad][ab][ak];");
            g.Append("[ad]").Append(dlg).Append("[adlg];");
            g.Append("[ab]").Append(bed).Append("[abed];");
            g.AppendFormat(CultureInfo.InvariantCulture, "[ak]pan=mono|c0=c{0},highpass=f=300,lowpass=f=3400[akey];", ci);
            g.Append("[abed][akey]").Append(duck).Append("[aduck];");
            g.Append("[adlg][aduck]amix=inputs=2:normalize=0");
            if (!stereoOut) g.Append(",aformat=channel_layouts=").Append(outLayout);
            return g.ToString();
        }

        /// <summary>
        /// Compressor threshold in dBFS: dialogue reference + margin, shifted by the dialogue lift of the smart downmix
        /// (centre at g_c instead of the standard -3 dB fold-down).
        /// </summary>
        public static double EffectiveCompressionThreshold(ProcessingPlan p)
        {
            SmartCompressionSettings c = p.Compression;
            if (c == null) return -20.0;
            if (double.IsNaN(c.DialogueRefLufs) || c.DialogueRefLufs == 0.0) return c.ThresholdDbfs;
            double lift = 0.0;
            if (p.UseSmartDownmix && p.Downmix != null)
            {
                if (p.Source == DialogueSource.CenterChannel && p.Output == OutputLayout.Stereo) lift = p.Downmix.CenterGainDb + 3.01;
                else lift = p.Downmix.CenterGainDb;
            }
            return c.DialogueRefLufs + 0.7 + c.AboveDialogueLu + lift;
        }

        private static void AppendPan(StringBuilder sb, int outCh, List<string> terms)
        {
            if (terms.Count == 0) return;
            sb.AppendFormat(CultureInfo.InvariantCulture, "|c{0}={1}", outCh, string.Join("+", terms.ToArray()));
        }

        private static bool IsLeft(SpeakerRole r)
        {
            return r == SpeakerRole.FrontLeft || r == SpeakerRole.BackLeft || r == SpeakerRole.SideLeft || r == SpeakerRole.FrontLeftCenter;
        }

        private static bool IsRight(SpeakerRole r)
        {
            return r == SpeakerRole.FrontRight || r == SpeakerRole.BackRight || r == SpeakerRole.SideRight || r == SpeakerRole.FrontRightCenter;
        }

        private static int Find(SpeakerRole[] roles, SpeakerRole r, int fallback)
        {
            for (int i = 0; i < roles.Length; i++) if (roles[i] == r) return i;
            return fallback;
        }

        private static double Clamp(double v, double lo, double hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }

        /// <summary>mpv options for a plan (excluding input/output selection).</summary>
        public static List<string> BuildMpvOptions(ProcessingPlan p)
        {
            List<string> args = new List<string>();
            if (p.LineDrc)
            {
                args.Add("--ad-lavc-ac3drc=1");
            }
            if (p.HeavyDrcViaDecoder)
            {
                args.Add("--ad-lavc-o=heavy_compr=1");
            }
            string graph = BuildGraph(p);
            if (graph != null)
            {
                int len = Encoding.UTF8.GetByteCount(graph);
                args.Add("--af=lavfi=graph=%" + len.ToString(CultureInfo.InvariantCulture) + "%" + graph);
            }
            args.Add(p.Output == OutputLayout.Stereo ? "--audio-channels=stereo" : "--audio-channels=5.1,stereo");
            return args;
        }
    }
}
