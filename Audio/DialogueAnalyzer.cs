using System;
using System.Collections.Generic;
using MPVDialogueImprovement.Mkv;

namespace MPVDialogueImprovement.Audio
{
    public enum DialogueSource
    {
        CenterChannel,
        MidSide,
        Mono
    }

    /// <summary>Distribution of dialogue-to-bed ratio (speech band) across dialogue blocks.</summary>
    public sealed class DbrStats
    {
        public double P10 { get; set; }
        public double P25 { get; set; }
        public double P50 { get; set; }
        /// <summary>Share of dialogue blocks where speech is less than 3 dB above the bed.</summary>
        public double BuriedPercent { get; set; }
        public int Blocks { get; set; }
    }

    /// <summary>Loudness / dynamics summary relative to dialogue (BS.1770-4 + EBU Tech 3342).</summary>
    public sealed class LoudnessSummary
    {
        public double IntegratedLufs { get; set; }
        public double LoudnessRangeLu { get; set; }
        public double ShortTermP10 { get; set; }
        public double ShortTermP95 { get; set; }
        public double MaxMomentaryLufs { get; set; }
        public double MaxShortTermLufs { get; set; }
        public double DialogueLufs { get; set; }
        public double PeakOverDialogueLu { get; set; }
        public double Excursion6SecPerHour { get; set; }
        public double Excursion10SecPerHour { get; set; }
        public double Excursion15SecPerHour { get; set; }
        public double SamplePeakDbfs { get; set; }
        public double TruePeakDbtp { get; set; }
    }

    /// <summary>
    /// Full analysis of a decoded multichannel sample: channel roles, dialogue mask, loudness,
    /// excursions and per-block speech-band powers for downmix what-if estimates.
    /// </summary>
    public sealed class DialogueAnalysis
    {
        public int SampleRate { get; set; }
        public int Channels { get; set; }
        public SpeakerRole[] Roles { get; set; }
        public DialogueSource Source { get; set; }
        public int CenterIndex { get; set; }
        public int LfeIndex { get; set; }
        public bool ChannelOrderVerified { get; set; }
        public string ChannelCheckNote { get; set; }
        public double AnalyzedSeconds { get; set; }
        public int WindowCount { get; set; }

        public LoudnessSummary Loudness { get; set; }
        public bool DialogueFound { get; set; }
        public double DialoguePercent { get; set; }
        /// <summary>Median speech-band power (dBFS) of the dialogue signal (C, M or mono) during dialogue.</summary>
        public double DialogueKeyDbfs { get; set; }
        /// <summary>Bed energy below 200 Hz minus dialogue speech-band energy, p90 over dialogue blocks (dB).</summary>
        public double LowEndMaskingP90Db { get; set; }
        public double LfeRelativeToCenterDb { get; set; }

        // Per-block data (100 ms blocks).
        internal int BlockCount;
        internal bool[] Valid;
        internal int[] WindowOf;
        internal double[] SampleTime;
        internal double[][] PowerK;   // [block][ch]
        internal double[][] PowerV;   // speech band
        internal double[][] PowerLow; // < 200 Hz
        internal double[][] PowerAll;
        internal double[] MidV;
        internal double[] SideV;
        internal bool[] Dialogue;

        public bool[] DialogueMask { get { return Dialogue; } }

        public int Blocks { get { return BlockCount; } }

        public double BlockSampleTime(int b) { return SampleTime[b]; }

        public bool HasCenter { get { return CenterIndex >= 0; } }

        /// <summary>
        /// Dialogue-to-bed ratio when the source is rendered with the given gains.
        /// For centre sources: center/surround/LFE gains (front L/R stay at 1); stereoOut folds C into both sides.
        /// For stereo sources: centerGain applies to Mid, surroundGain to Side.
        /// </summary>
        public DbrStats EstimateDbr(double centerGain, double surroundGain, double lfeGain, bool stereoOut)
        {
            List<double> v = new List<double>();
            for (int b = 0; b < BlockCount; b++)
            {
                if (!Valid[b] || Dialogue == null || !Dialogue[b]) continue;
                double dia, bed;
                if (Source == DialogueSource.CenterChannel)
                {
                    dia = (stereoOut ? 2.0 : 1.0) * centerGain * centerGain * PowerV[b][CenterIndex];
                    bed = 0.0;
                    for (int c = 0; c < Channels; c++)
                    {
                        if (c == CenterIndex) continue;
                        SpeakerRole r = Roles[c];
                        double g = r == SpeakerRole.Lfe ? lfeGain : (IsSurround(r) ? surroundGain : 1.0);
                        bed += g * g * PowerV[b][c];
                    }
                }
                else if (Source == DialogueSource.MidSide)
                {
                    dia = centerGain * centerGain * MidV[b];
                    bed = surroundGain * surroundGain * SideV[b];
                }
                else
                {
                    continue;
                }
                v.Add(Db(dia) - Db(bed));
            }
            DbrStats s = new DbrStats();
            s.Blocks = v.Count;
            if (v.Count == 0)
            {
                s.P10 = s.P25 = s.P50 = double.NaN;
                return s;
            }
            v.Sort();
            s.P10 = Stats.Percentile(v, 10);
            s.P25 = Stats.Percentile(v, 25);
            s.P50 = Stats.Percentile(v, 50);
            int buried = 0;
            foreach (double d in v) if (d < 3.0) buried++;
            s.BuriedPercent = 100.0 * buried / v.Count;
            return s;
        }

        /// <summary>Baseline: ITU/VLC-style downmix (C and surrounds at -3 dB) or unchanged stereo.</summary>
        public DbrStats BaselineDbr(bool stereoOut)
        {
            if (Source == DialogueSource.CenterChannel)
            {
                return stereoOut ? EstimateDbr(0.7071, 0.7071, 0.0, true) : EstimateDbr(1.0, 1.0, 1.0, false);
            }
            return EstimateDbr(1.0, 1.0, 1.0, true);
        }

        /// <summary>Recomputes loudness with a per-block gain (dB) applied, e.g. a decoder DRC gain track.</summary>
        public LoudnessSummary SimulateBlockGain(double[] blockGainDb)
        {
            double[] z = DialogueAnalyzer.ProgramPower(this);
            if (blockGainDb != null)
            {
                for (int b = 0; b < BlockCount; b++)
                {
                    double g = b < blockGainDb.Length ? blockGainDb[b] : 0.0;
                    z[b] *= Math.Pow(10.0, g / 10.0);
                }
            }
            return DialogueAnalyzer.Summarize(this, z, double.NaN, double.NaN);
        }

        internal static bool IsSurround(SpeakerRole r)
        {
            return r == SpeakerRole.BackLeft || r == SpeakerRole.BackRight || r == SpeakerRole.SideLeft ||
                   r == SpeakerRole.SideRight || r == SpeakerRole.BackCenter || r == SpeakerRole.Top;
        }

        internal static double Db(double p)
        {
            return 10.0 * Math.Log10(Math.Max(p, 1e-15));
        }
    }

    public static class Stats
    {
        public static double Percentile(List<double> sorted, double pct)
        {
            if (sorted == null || sorted.Count == 0) return double.NaN;
            if (sorted.Count == 1) return sorted[0];
            double pos = Math.Max(0.0, Math.Min(100.0, pct)) / 100.0 * (sorted.Count - 1);
            int lo = (int)Math.Floor(pos);
            int hi = (int)Math.Ceiling(pos);
            double f = pos - lo;
            return sorted[lo] * (1.0 - f) + sorted[hi] * f;
        }

        public static double LufsFromPower(double meanWeightedPower)
        {
            return -0.691 + 10.0 * Math.Log10(Math.Max(meanWeightedPower, 1e-15));
        }
    }

    /// <summary>
    /// Single-pass streaming analyzer over a decoded WAV built from sampled windows.
    /// Filters are reset at every window splice and the first block of each window is discarded.
    /// </summary>
    public static class DialogueAnalyzer
    {
        public const double BlockSeconds = 0.1;
        private const int SubFrames = 4;

        public static DialogueAnalysis Analyze(string wavPath, IList<SampleWindowInfo> windows)
        {
            return Analyze(wavPath, windows, null);
        }

        /// <summary>
        /// Analyzes a WAV. When reference is given (e.g. verifying processed output of the same sample),
        /// its dialogue mask is reused so before/after compare identical blocks.
        /// </summary>
        public static DialogueAnalysis Analyze(string wavPath, IList<SampleWindowInfo> windows, DialogueAnalysis reference)
        {
            using (WavStream wav = new WavStream(wavPath))
            {
                int sr = wav.SampleRate;
                int ch = wav.Channels;
                int blockLen = (int)Math.Round(sr * BlockSeconds);
                int subLen = blockLen / SubFrames;

                DialogueAnalysis a = new DialogueAnalysis();
                a.SampleRate = sr;
                a.Channels = ch;
                a.Roles = wav.Roles;
                a.CenterIndex = IndexOf(a.Roles, SpeakerRole.FrontCenter);
                a.LfeIndex = IndexOf(a.Roles, SpeakerRole.Lfe);
                if (ch == 1)
                {
                    a.Source = DialogueSource.Mono;
                }
                else if (a.CenterIndex >= 0 && ch >= 3)
                {
                    a.Source = DialogueSource.CenterChannel;
                }
                else
                {
                    a.Source = DialogueSource.MidSide;
                }
                int fl = IndexOf(a.Roles, SpeakerRole.FrontLeft);
                int fr = IndexOf(a.Roles, SpeakerRole.FrontRight);
                if (fl < 0) fl = 0;
                if (fr < 0) fr = Math.Min(1, ch - 1);

                List<long[]> ranges = BuildRanges(windows, wav);
                a.WindowCount = ranges.Count;

                List<bool> valid = new List<bool>();
                List<int> winOf = new List<int>();
                List<double> sTime = new List<double>();
                List<double[]> pk = new List<double[]>(), pv = new List<double[]>(), plo = new List<double[]>(), pall = new List<double[]>();
                List<double> midV = new List<double>(), sideV = new List<double>();
                List<double> subV = new List<double>();

                ChannelFilterBank[] banks = new ChannelFilterBank[ch];
                for (int c = 0; c < ch; c++) banks[c] = new ChannelFilterBank(sr);
                ChannelFilterBank midBank = new ChannelFilterBank(sr);
                ChannelFilterBank sideBank = new ChannelFilterBank(sr);
                double samplePeak = 0.0;
                TruePeakMeter tp = new TruePeakMeter(ch);

                double[] buf = new double[blockLen * ch];
                for (int w = 0; w < ranges.Count; w++)
                {
                    long start = ranges[w][0], end = ranges[w][1];
                    wav.SeekFrame(start);
                    for (int c = 0; c < ch; c++) banks[c].Reset();
                    midBank.Reset();
                    sideBank.Reset();
                    tp.Reset();
                    long pos = start;
                    int blockInWindow = 0;
                    while (pos + blockLen <= end)
                    {
                        int got = wav.Read(buf, blockLen);
                        if (got < blockLen) break;
                        double[] sk = new double[ch], sv = new double[ch], sl = new double[ch], sa = new double[ch];
                        double sMidV = 0.0, sSideV = 0.0;
                        double[] subAcc = new double[SubFrames];
                        int idx = 0;
                        for (int i = 0; i < blockLen; i++)
                        {
                            double dlgVoice = 0.0;
                            for (int c = 0; c < ch; c++, idx++)
                            {
                                double x = buf[idx];
                                double k, v, lo;
                                banks[c].Process(x, out k, out v, out lo);
                                sk[c] += k * k;
                                sv[c] += v * v;
                                sl[c] += lo * lo;
                                sa[c] += x * x;
                                double ax = Math.Abs(x);
                                if (ax > samplePeak) samplePeak = ax;
                                tp.Process(c, x);
                                if (c == a.CenterIndex && a.Source == DialogueSource.CenterChannel) dlgVoice = v * v;
                                if (a.Source == DialogueSource.Mono) dlgVoice = v * v;
                            }
                            if (a.Source == DialogueSource.MidSide)
                            {
                                double l = buf[idx - ch + fl], r = buf[idx - ch + fr];
                                double mk, mv, ml, xk, xv, xl;
                                midBank.Process(0.5 * (l + r), out mk, out mv, out ml);
                                sideBank.Process(0.5 * (l - r), out xk, out xv, out xl);
                                sMidV += mv * mv;
                                sSideV += xv * xv;
                                dlgVoice = mv * mv;
                            }
                            int si = Math.Min(SubFrames - 1, i / Math.Max(1, subLen));
                            subAcc[si] += dlgVoice;
                        }
                        for (int c = 0; c < ch; c++)
                        {
                            sk[c] /= blockLen; sv[c] /= blockLen; sl[c] /= blockLen; sa[c] /= blockLen;
                        }
                        pk.Add(sk); pv.Add(sv); plo.Add(sl); pall.Add(sa);
                        midV.Add(sMidV / blockLen);
                        sideV.Add(sSideV / blockLen);
                        for (int s = 0; s < SubFrames; s++) subV.Add(subAcc[s] / Math.Max(1, subLen));
                        valid.Add(blockInWindow > 0); // first block of each window carries filter warm-up
                        winOf.Add(w);
                        sTime.Add((double)pos / sr);
                        pos += blockLen;
                        blockInWindow++;
                    }
                }

                a.BlockCount = valid.Count;
                a.Valid = valid.ToArray();
                a.WindowOf = winOf.ToArray();
                a.SampleTime = sTime.ToArray();
                a.PowerK = pk.ToArray();
                a.PowerV = pv.ToArray();
                a.PowerLow = plo.ToArray();
                a.PowerAll = pall.ToArray();
                a.MidV = midV.ToArray();
                a.SideV = sideV.ToArray();
                int validCount = 0;
                foreach (bool v in a.Valid) if (v) validCount++;
                a.AnalyzedSeconds = validCount * BlockSeconds;

                VerifyChannelRoles(a);

                if (reference != null && reference.Dialogue != null && reference.BlockCount == a.BlockCount)
                {
                    a.Dialogue = (bool[])reference.Dialogue.Clone();
                    a.DialogueFound = reference.DialogueFound;
                }
                else
                {
                    DetectDialogue(a, subV.ToArray());
                }

                int dlgBlocks = 0;
                for (int b = 0; b < a.BlockCount; b++) if (a.Valid[b] && a.Dialogue[b]) dlgBlocks++;
                a.DialoguePercent = validCount > 0 ? 100.0 * dlgBlocks / validCount : 0.0;

                double[] z = ProgramPower(a);
                a.Loudness = Summarize(a, z, 20.0 * Math.Log10(Math.Max(samplePeak, 1e-12)), tp.PeakDbtp);
                ComputeDialogueExtras(a);
                return a;
            }
        }

        private static List<long[]> BuildRanges(IList<SampleWindowInfo> windows, WavStream wav)
        {
            List<long[]> ranges = new List<long[]>();
            long total = wav.TotalFrames;
            if (windows != null)
            {
                foreach (SampleWindowInfo w in windows)
                {
                    long s = (long)Math.Round(w.SampleStartSeconds * wav.SampleRate);
                    long e = (long)Math.Round(w.SampleEndSeconds * wav.SampleRate);
                    s = Math.Max(0, Math.Min(s, total));
                    e = Math.Max(s, Math.Min(e, total));
                    if (e - s >= wav.SampleRate / 2) ranges.Add(new long[] { s, e });
                }
            }
            if (ranges.Count == 0)
            {
                ranges.Add(new long[] { 0, total });
            }
            return ranges;
        }

        private static int IndexOf(SpeakerRole[] roles, SpeakerRole r)
        {
            for (int i = 0; i < roles.Length; i++) if (roles[i] == r) return i;
            return -1;
        }

        /// <summary>Spectral sanity check of the declared layout: LFE must be band-limited, centre must be speech-heavy.</summary>
        private static void VerifyChannelRoles(DialogueAnalysis a)
        {
            a.ChannelOrderVerified = true;
            a.ChannelCheckNote = "layout from WAV channel mask";
            if (a.LfeIndex >= 0)
            {
                double all = 0, low = 0;
                for (int b = 0; b < a.BlockCount; b++)
                {
                    if (!a.Valid[b]) continue;
                    all += a.PowerAll[b][a.LfeIndex];
                    low += a.PowerLow[b][a.LfeIndex];
                }
                if (all > 1e-10 && low / all < 0.8)
                {
                    a.ChannelOrderVerified = false;
                    a.ChannelCheckNote = "LFE channel carries wide-band content: layout may be mislabeled";
                }
            }
            if (a.CenterIndex >= 0)
            {
                double best = -1; int bestIdx = -1;
                for (int c = 0; c < a.Channels; c++)
                {
                    if (c == a.LfeIndex) continue;
                    double all = 0, v = 0;
                    for (int b = 0; b < a.BlockCount; b++)
                    {
                        if (!a.Valid[b]) continue;
                        all += a.PowerAll[b][c];
                        v += a.PowerV[b][c];
                    }
                    double frac = all > 1e-12 ? v / all : 0;
                    if (frac > best) { best = frac; bestIdx = c; }
                }
                if (bestIdx >= 0 && bestIdx != a.CenterIndex)
                {
                    a.ChannelCheckNote = "centre is not the most speech-heavy channel (music-led sample or unusual mix)";
                }
                if (a.LfeIndex >= 0)
                {
                    double pc = 0, pl = 0;
                    for (int b = 0; b < a.BlockCount; b++)
                    {
                        if (!a.Valid[b]) continue;
                        pc += a.PowerAll[b][a.CenterIndex];
                        pl += a.PowerAll[b][a.LfeIndex];
                    }
                    a.LfeRelativeToCenterDb = DialogueAnalysis.Db(pl) - DialogueAnalysis.Db(pc);
                }
            }
        }

        private static void DetectDialogue(DialogueAnalysis a, double[] subV)
        {
            int n = a.BlockCount;
            double[] dlg = new double[n], bed = new double[n], dlgAll = new double[n];
            for (int b = 0; b < n; b++)
            {
                if (a.Source == DialogueSource.CenterChannel)
                {
                    dlg[b] = a.PowerV[b][a.CenterIndex];
                    dlgAll[b] = a.PowerAll[b][a.CenterIndex];
                    double sum = 0; int cnt = 0;
                    for (int c = 0; c < a.Channels; c++)
                    {
                        if (c == a.CenterIndex || c == a.LfeIndex) continue;
                        sum += a.PowerV[b][c];
                        cnt++;
                    }
                    bed[b] = cnt > 0 ? sum / cnt : 1e-15;
                }
                else if (a.Source == DialogueSource.MidSide)
                {
                    dlg[b] = a.MidV[b];
                    dlgAll[b] = a.MidV[b] * 3.0;
                    bed[b] = a.SideV[b];
                }
                else
                {
                    dlg[b] = a.PowerV[b][0];
                    dlgAll[b] = a.PowerAll[b][0];
                    bed[b] = a.PowerAll[b][0] - a.PowerV[b][0];
                }
            }

            List<double> act = new List<double>();
            for (int b = 0; b < n; b++)
            {
                if (a.Valid[b] && DialogueAnalysis.Db(dlgAll[b]) > -60.0) act.Add(DialogueAnalysis.Db(dlg[b]));
            }
            act.Sort();
            double thr = act.Count > 0 ? Stats.Percentile(act, 25) : -60.0;
            double spatialThr = a.Source == DialogueSource.CenterChannel ? 6.0 : (a.Source == DialogueSource.MidSide ? 10.0 : -3.0);
            double modThr = a.Source == DialogueSource.CenterChannel ? 4.0 : 6.0;

            bool[] cand = new bool[n];
            for (int b = 0; b < n; b++)
            {
                if (!a.Valid[b]) continue;
                double d = DialogueAnalysis.Db(dlg[b]);
                if (DialogueAnalysis.Db(dlgAll[b]) <= -60.0 || d <= thr) continue;
                if (d - DialogueAnalysis.Db(bed[b]) <= spatialThr) continue;
                if (Modulation(a, subV, b) < modThr) continue;
                cand[b] = true;
            }

            bool[] mask = new bool[n];
            int found = 0;
            for (int b = 0; b < n; b++)
            {
                if (!a.Valid[b]) continue;
                int hits = 0, tot = 0;
                for (int k = b - 5; k <= b + 4; k++)
                {
                    if (k < 0 || k >= n || a.WindowOf[k] != a.WindowOf[b] || !a.Valid[k]) continue;
                    tot++;
                    if (cand[k]) hits++;
                }
                // Speech has syllable gaps: 40% of the surrounding second marks the block as dialogue.
                mask[b] = tot > 0 && hits >= 0.4 * tot;
                if (mask[b]) found++;
            }
            a.Dialogue = mask;
            a.DialogueFound = found >= 20;
        }

        /// <summary>Syllabic modulation depth (p85 - p25 of 25 ms speech-band energy) over ~1.6 s around a block.</summary>
        private static double Modulation(DialogueAnalysis a, double[] subV, int b)
        {
            List<double> v = new List<double>(64);
            for (int k = b - 7; k <= b + 8; k++)
            {
                if (k < 0 || k >= a.BlockCount || a.WindowOf[k] != a.WindowOf[b] || !a.Valid[k]) continue;
                for (int s = 0; s < SubFrames; s++)
                {
                    v.Add(Math.Max(-80.0, DialogueAnalysis.Db(subV[k * SubFrames + s])));
                }
            }
            if (v.Count < 16) return 0.0;
            v.Sort();
            return Stats.Percentile(v, 85) - Stats.Percentile(v, 25);
        }

        internal static double[] ProgramPower(DialogueAnalysis a)
        {
            double[] z = new double[a.BlockCount];
            for (int b = 0; b < a.BlockCount; b++)
            {
                double s = 0;
                for (int c = 0; c < a.Channels; c++)
                {
                    SpeakerRole r = a.Roles[c];
                    double g = r == SpeakerRole.Lfe ? 0.0 : (DialogueAnalysis.IsSurround(r) ? 1.41 : 1.0);
                    s += g * a.PowerK[b][c];
                }
                z[b] = s;
            }
            return z;
        }

        internal static LoudnessSummary Summarize(DialogueAnalysis a, double[] z, double samplePeakDb, double truePeakDb)
        {
            int n = a.BlockCount;
            List<double> momPow = new List<double>();
            List<double> momLufs = new List<double>();
            List<double> stLufs = new List<double>();
            double maxMom = -200, maxSt = -200;
            double[] mom = new double[n];
            bool[] momValid = new bool[n];
            for (int b = 0; b < n; b++)
            {
                if (SameWindowValid(a, b, 4))
                {
                    double p = (z[b] + z[b - 1] + z[b - 2] + z[b - 3]) / 4.0;
                    mom[b] = Stats.LufsFromPower(p);
                    momValid[b] = true;
                    momPow.Add(p);
                    momLufs.Add(mom[b]);
                    if (mom[b] > maxMom) maxMom = mom[b];
                }
                if (SameWindowValid(a, b, 30))
                {
                    double p = 0;
                    for (int k = 0; k < 30; k++) p += z[b - k];
                    double l = Stats.LufsFromPower(p / 30.0);
                    stLufs.Add(l);
                    if (l > maxSt) maxSt = l;
                }
            }

            LoudnessSummary s = new LoudnessSummary();
            s.SamplePeakDbfs = samplePeakDb;
            s.TruePeakDbtp = truePeakDb;
            s.MaxMomentaryLufs = maxMom;
            s.MaxShortTermLufs = maxSt;
            s.IntegratedLufs = Gate(momPow, 10.0);

            // EBU 3342 LRA from short-term values.
            List<double> g1 = new List<double>();
            foreach (double l in stLufs) if (l > -70.0) g1.Add(l);
            if (g1.Count > 0)
            {
                double meanPow = 0;
                foreach (double l in g1) meanPow += Math.Pow(10.0, (l + 0.691) / 10.0);
                double rel = Stats.LufsFromPower(meanPow / g1.Count) - 20.0;
                List<double> g2 = new List<double>();
                foreach (double l in g1) if (l > rel) g2.Add(l);
                g2.Sort();
                s.ShortTermP10 = Stats.Percentile(g2, 10);
                s.ShortTermP95 = Stats.Percentile(g2, 95);
                s.LoudnessRangeLu = s.ShortTermP95 - s.ShortTermP10;
            }
            else
            {
                s.ShortTermP10 = s.ShortTermP95 = double.NaN;
                s.LoudnessRangeLu = 0;
            }

            // Dialogue loudness: mean weighted power over dialogue blocks.
            double dSum = 0; int dCnt = 0;
            if (a.Dialogue != null)
            {
                for (int b = 0; b < n; b++)
                {
                    if (a.Valid[b] && a.Dialogue[b]) { dSum += z[b]; dCnt++; }
                }
            }
            s.DialogueLufs = dCnt >= 10 ? Stats.LufsFromPower(dSum / dCnt) : s.IntegratedLufs - 2.0;

            int e6 = 0, e10 = 0, e15 = 0, mc = 0;
            for (int b = 0; b < n; b++)
            {
                if (!momValid[b]) continue;
                mc++;
                double over = mom[b] - s.DialogueLufs;
                if (over > 6) e6++;
                if (over > 10) e10++;
                if (over > 15) e15++;
            }
            double scale = mc > 0 ? 3600.0 / (mc * BlockSeconds) : 0.0;
            s.Excursion6SecPerHour = e6 * BlockSeconds * scale;
            s.Excursion10SecPerHour = e10 * BlockSeconds * scale;
            s.Excursion15SecPerHour = e15 * BlockSeconds * scale;
            s.PeakOverDialogueLu = maxMom - s.DialogueLufs;
            return s;
        }

        private static bool SameWindowValid(DialogueAnalysis a, int b, int len)
        {
            if (b - len + 1 < 0) return false;
            int w = a.WindowOf[b];
            for (int k = b - len + 1; k <= b; k++)
            {
                if (!a.Valid[k] || a.WindowOf[k] != w) return false;
            }
            return true;
        }

        private static double Gate(List<double> blockPow, double relGateLu)
        {
            double sum = 0; int cnt = 0;
            foreach (double p in blockPow) if (Stats.LufsFromPower(p) > -70.0) { sum += p; cnt++; }
            if (cnt == 0) return -70.0;
            double rel = Stats.LufsFromPower(sum / cnt) - relGateLu;
            double sum2 = 0; int cnt2 = 0;
            foreach (double p in blockPow) if (Stats.LufsFromPower(p) > rel && Stats.LufsFromPower(p) > -70.0) { sum2 += p; cnt2++; }
            return cnt2 > 0 ? Stats.LufsFromPower(sum2 / cnt2) : -70.0;
        }

        private static void ComputeDialogueExtras(DialogueAnalysis a)
        {
            List<double> key = new List<double>();
            List<double> lowMask = new List<double>();
            for (int b = 0; b < a.BlockCount; b++)
            {
                if (!a.Valid[b] || !a.Dialogue[b]) continue;
                double dv;
                double lowBed = 0;
                if (a.Source == DialogueSource.CenterChannel)
                {
                    dv = a.PowerV[b][a.CenterIndex];
                    for (int c = 0; c < a.Channels; c++)
                    {
                        if (c == a.CenterIndex || c == a.LfeIndex) continue;
                        lowBed += (DialogueAnalysis.IsSurround(a.Roles[c]) ? 0.5 : 1.0) * a.PowerLow[b][c];
                    }
                }
                else if (a.Source == DialogueSource.MidSide)
                {
                    dv = a.MidV[b];
                    for (int c = 0; c < a.Channels; c++) lowBed += a.PowerLow[b][c];
                }
                else
                {
                    dv = a.PowerV[b][0];
                    lowBed = a.PowerLow[b][0];
                }
                key.Add(DialogueAnalysis.Db(dv));
                lowMask.Add(DialogueAnalysis.Db(lowBed) - DialogueAnalysis.Db(dv));
            }
            key.Sort();
            lowMask.Sort();
            a.DialogueKeyDbfs = key.Count > 0 ? Stats.Percentile(key, 50) : -40.0;
            a.LowEndMaskingP90Db = lowMask.Count > 0 ? Stats.Percentile(lowMask, 90) : double.NaN;
        }
    }
}
