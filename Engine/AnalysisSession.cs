using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using MPVDialogueImprovement.Audio;
using MPVDialogueImprovement.Mkv;
using MPVDialogueImprovement.Mpv;

namespace MPVDialogueImprovement.Engine
{
    public sealed class VerificationResult
    {
        public ProcessingPlan Plan { get; set; }
        public LoudnessSummary Loudness { get; set; }
        public DbrStats PredictedDbr { get; set; }
        public int RenderPasses { get; set; }
    }

    public sealed class TrackAnalysisResult
    {
        public MkvFileInfo File { get; set; }
        public MkvAudioTrack Track { get; set; }
        public int MpvAid { get; set; }
        public OutputLayout Output { get; set; }
        public double TargetDialogueLufs { get; set; }
        public DialogueAnalysis Source { get; set; }
        public DolbyMetadataProfile Dolby { get; set; }
        public List<OptionSuggestion> Options { get; set; }
        public ProcessingPlan RecommendedPlan { get; set; }
        public VerificationResult Baseline { get; set; }
        public VerificationResult Processed { get; set; }
        public double SampleSeconds { get; set; }
        public int SampleWindows { get; set; }

        internal string WorkDir;
        internal string SampleInput;        // sample.mkv (Matroska) or sample_native.wav
        internal string BitstreamInput;     // input that still carries the codec bitstream (sample.mkv or EDL)
        internal List<SampleWindowInfo> Windows;
        internal string NativeLayout;
    }

    /// <summary>
    /// End-to-end analysis: sample the track, decode with mpv, measure dialogue/loudness, read Dolby metadata,
    /// rank the options, then render baseline and processed audio through mpv and re-measure both.
    /// </summary>
    public static class AnalysisSession
    {
        public const int SampleWindowCount = 36;
        public const double SampleWindowSeconds = 6.0;
        private const int RenderTimeoutMs = 15 * 60 * 1000;

        public static string CacheRoot
        {
            get { return Path.Combine(MpvLocator.SettingsDirectory, "cache"); }
        }

        public static MkvFileInfo InspectMedia(string mpvConsole, string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Media file not found.", path);
            if (IsMatroska(path))
            {
                try
                {
                    MkvFileInfo mkv = MkvTrackParser.InspectFile(path);
                    mkv.IsMatroska = true;
                    return mkv;
                }
                catch (InvalidDataException)
                {
                    if (string.IsNullOrEmpty(mpvConsole)) throw;
                }
            }
            if (string.IsNullOrEmpty(mpvConsole)) throw new InvalidOperationException("mpv is required to read non-Matroska files.");
            return MpvRunner.Probe(mpvConsole, path, Path.Combine(MpvLocator.SettingsDirectory, "probe"));
        }

        public static bool IsMatroska(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64))
                {
                    byte[] h = new byte[4];
                    return fs.Read(h, 0, 4) == 4 && h[0] == 0x1A && h[1] == 0x45 && h[2] == 0xDF && h[3] == 0xA3;
                }
            }
            catch
            {
                return false;
            }
        }

        public static string LayoutForChannels(int ch)
        {
            switch (ch)
            {
                case 1: return "mono";
                case 2: return "stereo";
                case 3: return "3.0";
                case 4: return "quad";
                case 5: return "5.0";
                case 6: return "5.1";
                case 7: return "6.1";
                case 8: return "7.1";
                default: return "auto";
            }
        }

        public static TrackAnalysisResult Analyze(
            string mpvConsole,
            MkvFileInfo file,
            MkvAudioTrack track,
            OutputLayout output,
            double targetDialogueLufs,
            Action<string> status)
        {
            TrackAnalysisResult r = new TrackAnalysisResult();
            r.File = file;
            r.Track = track;
            r.MpvAid = file.IsMatroska ? track.AudioIndex + 1 : (int)track.TrackNumber;
            r.Output = output;
            r.TargetDialogueLufs = targetDialogueLufs;
            r.WorkDir = Path.Combine(MpvLocator.SettingsDirectory, "temp", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(r.WorkDir);
            r.NativeLayout = LayoutForChannels(track.Channels);

            string rawWav = Path.Combine(r.WorkDir, "source.wav");
            if (file.IsMatroska)
            {
                Report(status, string.Format(CultureInfo.InvariantCulture, "Sampling {0} x {1:0} s windows from the Matroska file...", SampleWindowCount, SampleWindowSeconds));
                string sampleMkv = Path.Combine(r.WorkDir, "sample.mkv");
                MkvSampleExtraction ex = MkvTrackParser.ExtractAudioSampleWithWindows(file, track, sampleMkv, SampleWindowCount, (int)(SampleWindowSeconds * 1000));
                r.Windows = ex.Windows;
                r.SampleInput = sampleMkv;
                r.BitstreamInput = sampleMkv;
                Report(status, "Decoding sample with mpv...");
                // The sample MKV carries only the chosen track, so mpv's aid is 1.
                MpvRunner.RenderToWav(mpvConsole, sampleMkv, 1, rawWav, r.NativeLayout, null, r.WorkDir, RenderTimeoutMs);
            }
            else
            {
                List<double> starts = SelectStarts(file.DurationSeconds, SampleWindowCount, SampleWindowSeconds);
                Report(status, string.Format(CultureInfo.InvariantCulture, "Sampling {0} windows through mpv (EDL)...", starts.Count));
                string edl = starts.Count > 1 ? MpvRunner.BuildEdl(file.FilePath, starts, SampleWindowSeconds) : file.FilePath;
                MpvRunner.RenderToWav(mpvConsole, edl, r.MpvAid, rawWav, r.NativeLayout, null, r.WorkDir, RenderTimeoutMs);
                r.Windows = new List<SampleWindowInfo>();
                double cursor = 0;
                foreach (double s in starts)
                {
                    SampleWindowInfo w = new SampleWindowInfo();
                    w.SourceStartSeconds = s;
                    w.SourceEndSeconds = s + SampleWindowSeconds;
                    w.SampleStartSeconds = cursor;
                    w.SampleEndSeconds = cursor + SampleWindowSeconds;
                    cursor += SampleWindowSeconds;
                    r.Windows.Add(w);
                }
                if (starts.Count <= 1) r.Windows = null;
                r.SampleInput = rawWav;
                r.BitstreamInput = edl;
            }

            Report(status, "Measuring dialogue, loudness and masking...");
            r.Source = DialogueAnalyzer.Analyze(rawWav, r.Windows);
            r.SampleSeconds = r.Source.AnalyzedSeconds;
            r.SampleWindows = r.Source.WindowCount;

            Report(status, "Reading Dolby bitstream metadata (dialnorm, heavy DRC, downmix levels)...");
            r.Dolby = ReadDolbyMetadata(file, track, r.SampleInput);

            Report(status, "Rendering baseline (plain mpv) for comparison...");
            ProcessingPlan basePlan = new ProcessingPlan();
            basePlan.Output = output;
            basePlan.Source = r.Source.Source;
            basePlan.SourceRoles = r.Source.Roles;
            basePlan.Dolby = r.Dolby;
            r.Baseline = Render(mpvConsole, r, basePlan, true, status);

            DrcMeasurements m = null;
            if (r.Dolby != null && r.Dolby.Frames > 0)
            {
                m = new DrcMeasurements();
                m.Baseline = r.Baseline.Loudness;
                Report(status, "Measuring the stream's own Dolby DRC (line mode)...");
                ProcessingPlan lp = basePlan.Clone();
                lp.UseHeavyDrc = true;
                lp.DrcMode = DolbyDrcMode.Line;
                m.Line = Render(mpvConsole, r, lp, false, status).Loudness;
                m.HeavyPossible = r.Dolby.HeavyDrcDetected && (file.IsMatroska || !r.Dolby.IsEac3);
                if (r.Dolby.HeavyDrcDetected && !m.HeavyPossible)
                {
                    m.HeavyUnavailableReason = "heavy DRC words found, but E-AC-3 outside Matroska has no frame timestamps for the gain-track workaround.";
                }
                if (m.HeavyPossible)
                {
                    Report(status, "Measuring the stream's heavy (RF/night) DRC profile...");
                    ProcessingPlan hp = basePlan.Clone();
                    hp.UseHeavyDrc = true;
                    hp.DrcMode = DolbyDrcMode.Heavy;
                    m.Heavy = Render(mpvConsole, r, hp, false, status).Loudness;
                }
            }

            ProcessingPlan plan;
            r.Options = PlanAdvisor.Suggest(r.Source, r.Dolby, output, m, out plan);
            r.RecommendedPlan = plan;
            r.Processed = Verify(mpvConsole, r, plan, status);
            return r;
        }

        /// <summary>Renders the sample through a plan, measures it on the source's dialogue blocks and closes the level loop.</summary>
        public static VerificationResult Verify(string mpvConsole, TrackAnalysisResult r, ProcessingPlan plan, Action<string> status)
        {
            ProcessingPlan p = plan.Clone();
            if (double.IsNaN(r.TargetDialogueLufs))
            {
                p.LevelGainDb = 0;
            }
            else
            {
                p.LevelGainDb = Clamp(r.TargetDialogueLufs - r.Baseline.Loudness.DialogueLufs, -10, 15);
            }
            if (p.IsPassthrough)
            {
                VerificationResult same = new VerificationResult();
                same.Plan = p;
                same.Loudness = r.Baseline.Loudness;
                same.PredictedDbr = r.Baseline.PredictedDbr;
                return same;
            }
            Report(status, "Rendering processed sample through mpv: " + p.Describe());
            VerificationResult v = Render(mpvConsole, r, p, false, status);
            if (!double.IsNaN(r.TargetDialogueLufs))
            {
                double err = r.TargetDialogueLufs - v.Loudness.DialogueLufs;
                if (Math.Abs(err) > 0.75)
                {
                    p.LevelGainDb = Clamp(p.LevelGainDb + err, -10, 18);
                    Report(status, string.Format(CultureInfo.InvariantCulture, "Correcting dialogue level by {0:+0.0;-0.0} dB and re-verifying...", err));
                    v = Render(mpvConsole, r, p, false, status);
                    v.RenderPasses = 2;
                }
            }
            return v;
        }

        private static VerificationResult Render(string mpvConsole, TrackAnalysisResult r, ProcessingPlan p, bool baseline, Action<string> status)
        {
            string outWav = Path.Combine(r.WorkDir, baseline ? "baseline.wav" : "processed.wav");
            List<string> opts = baseline ? new List<string>() : MpvFilterBuilder.BuildMpvOptions(p);
            if (!baseline && p.HeavyDrcViaGainTrack)
            {
                r.Dolby.WriteSendCmdFile(Path.Combine(r.WorkDir, MpvFilterBuilder.DrcCommandFileName), 0.0);
            }
            string layout = p.Output == OutputLayout.Stereo ? "stereo" : (r.Source.Channels >= 6 ? "5.1" : r.NativeLayout);
            bool needBitstream = !baseline && p.NeedsBitstream;
            string input = needBitstream ? r.BitstreamInput : r.SampleInput;
            int aid = input == r.SampleInput && r.File.IsMatroska ? 1 : (input == r.SampleInput ? 0 : r.MpvAid);
            if (r.File.IsMatroska) aid = 1;
            MpvRunner.RenderToWav(mpvConsole, input, aid, outWav, layout, opts, r.WorkDir, RenderTimeoutMs);
            DialogueAnalysis a = DialogueAnalyzer.Analyze(outWav, r.Windows, r.Source);
            VerificationResult v = new VerificationResult();
            v.Plan = p;
            v.Loudness = a.Loudness;
            v.RenderPasses = 1;
            bool stereoOut = p.Output == OutputLayout.Stereo;
            if (!baseline && p.UseSmartDownmix && p.Downmix != null)
            {
                v.PredictedDbr = r.Source.EstimateDbr(PlanAdvisor.Lin(p.Downmix.CenterGainDb), PlanAdvisor.Lin(p.Downmix.SurroundGainDb), 0.0, stereoOut);
            }
            else
            {
                v.PredictedDbr = r.Source.BaselineDbr(stereoOut);
            }
            try { File.Delete(outWav); } catch { }
            return v;
        }

        private static DolbyMetadataProfile ReadDolbyMetadata(MkvFileInfo file, MkvAudioTrack track, string sampleInput)
        {
            try
            {
                if (file.IsMatroska)
                {
                    if (!DolbyMetadataScanner.IsDolbyCodec(track.CodecId)) return null;
                    return DolbyMetadataScanner.ScanMatroska(sampleInput, track.TrackNumber, true, null);
                }
                if (track.CodecId == "A_AC3" || track.CodecId == "A_EAC3")
                {
                    return DolbyMetadataScanner.ScanRawRegions(file.FilePath, 12, 2 * 1024 * 1024);
                }
            }
            catch
            {
            }
            return null;
        }

        private static readonly Dictionary<string, System.Threading.Tasks.Task> Prescans = new Dictionary<string, System.Threading.Tasks.Task>();
        private static readonly Dictionary<string, double> PrescanProgress = new Dictionary<string, double>();

        private static string GainTrackDir(TrackAnalysisResult r)
        {
            return Path.Combine(CacheRoot, CacheKey(r.File.FilePath, r.Track.TrackNumber));
        }

        /// <summary>True when playback with E-AC-3 heavy DRC can start immediately (gain track already cached).</summary>
        public static bool IsGainTrackReady(TrackAnalysisResult r)
        {
            return File.Exists(Path.Combine(GainTrackDir(r), "gaintrack.tsv"));
        }

        /// <summary>0..1 progress of a running background prescan, or -1 when none is running.</summary>
        public static double GainTrackPrescanProgress(TrackAnalysisResult r)
        {
            string key = GainTrackDir(r);
            lock (Prescans)
            {
                System.Threading.Tasks.Task t;
                if (!Prescans.TryGetValue(key, out t) || t.IsCompleted) return -1;
                double p;
                return PrescanProgress.TryGetValue(key, out p) ? p : 0.0;
            }
        }

        /// <summary>
        /// Starts (once per file+track) a background read of the whole track's heavy-DRC words. Over slow shares this
        /// reads roughly the whole file, so it starts right after analysis instead of on Play.
        /// </summary>
        public static System.Threading.Tasks.Task StartGainTrackPrescan(TrackAnalysisResult r)
        {
            if (!r.File.IsMatroska || r.Dolby == null || !r.Dolby.IsEac3 || !r.Dolby.HeavyDrcDetected) return null;
            string dir = GainTrackDir(r);
            string gainFile = Path.Combine(dir, "gaintrack.tsv");
            lock (Prescans)
            {
                System.Threading.Tasks.Task existing;
                if (Prescans.TryGetValue(dir, out existing) && (!existing.IsFaulted)) return existing;
                if (File.Exists(gainFile)) return null;
                MkvFileInfo file = r.File;
                long track = r.Track.TrackNumber;
                System.Threading.Tasks.Task t = System.Threading.Tasks.Task.Factory.StartNew(delegate
                {
                    DolbyMetadataProfile full = DolbyMetadataScanner.ScanMatroskaParallel(file, track, 8, delegate(double f)
                    {
                        lock (Prescans) PrescanProgress[dir] = f;
                    });
                    Directory.CreateDirectory(dir);
                    string tmp = gainFile + ".tmp";
                    SaveGainTrack(tmp, full);
                    if (File.Exists(gainFile)) File.Delete(gainFile);
                    File.Move(tmp, gainFile);
                }, System.Threading.Tasks.TaskCreationOptions.LongRunning);
                Prescans[dir] = t;
                return t;
            }
        }

        /// <summary>
        /// Builds the mpv options for playing the original file with a plan. For E-AC-3 heavy DRC it uses the cached
        /// gain track, waiting for (or starting) the background prescan if needed; mpv must run in workingDirectory.
        /// </summary>
        public static List<string> PreparePlayback(TrackAnalysisResult r, ProcessingPlan plan, Action<string> status, out string workingDirectory)
        {
            workingDirectory = null;
            if (plan.HeavyDrcViaGainTrack)
            {
                string dir = GainTrackDir(r);
                string gainFile = Path.Combine(dir, "gaintrack.tsv");
                if (!File.Exists(gainFile))
                {
                    System.Threading.Tasks.Task scan = StartGainTrackPrescan(r);
                    while (scan != null && !scan.Wait(1000))
                    {
                        Report(status, string.Format(CultureInfo.InvariantCulture,
                            "Reading the heavy-DRC gain track (one time per file, cached)... {0:0}%", Math.Max(0, GainTrackPrescanProgress(r)) * 100));
                    }
                    if (scan != null && scan.IsFaulted) throw scan.Exception.GetBaseException();
                }
                DolbyMetadataProfile full = LoadGainTrack(gainFile, r.Dolby);
                full.WriteSendCmdFile(Path.Combine(dir, MpvFilterBuilder.DrcCommandFileName), 0.0);
                workingDirectory = dir;
            }
            List<string> opts = MpvFilterBuilder.BuildMpvOptions(plan);
            opts.Insert(0, "--force-media-title=" + Path.GetFileName(r.File.FilePath) + "  [MPV Dialogue Improvement: " + plan.Describe() + "]");
            return opts;
        }

        private static void SaveGainTrack(string path, DolbyMetadataProfile p)
        {
            StringBuilder sb = new StringBuilder();
            foreach (DrcGainPoint g in p.GainTrack)
            {
                sb.Append(g.Time.ToString("0.####", CultureInfo.InvariantCulture)).Append('\t')
                  .Append(g.GainDb.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
            }
            File.WriteAllText(path, sb.ToString());
        }

        private static DolbyMetadataProfile LoadGainTrack(string path, DolbyMetadataProfile template)
        {
            DolbyMetadataProfile p = new DolbyMetadataProfile();
            p.Codec = template != null ? template.Codec : "E-AC-3";
            foreach (string line in File.ReadAllLines(path))
            {
                string[] parts = line.Split('\t');
                if (parts.Length != 2) continue;
                double t, g;
                if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out t) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out g))
                {
                    p.GainTrack.Add(new DrcGainPoint(t, g));
                }
            }
            return p;
        }

        private static string CacheKey(string path, long track)
        {
            FileInfo fi = new FileInfo(path);
            string key = path.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + "|" + track;
            using (SHA1 sha = SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < 8; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static void Cleanup(TrackAnalysisResult r)
        {
            if (r == null || string.IsNullOrEmpty(r.WorkDir)) return;
            try { if (Directory.Exists(r.WorkDir)) Directory.Delete(r.WorkDir, true); } catch { }
        }

        private static List<double> SelectStarts(double duration, int count, double len)
        {
            List<double> starts = new List<double>();
            if (duration <= 0 || duration <= len * 2)
            {
                starts.Add(0);
                return starts;
            }
            double margin = Math.Min(30.0, duration / 12.0);
            double span = Math.Max(len, duration - 2 * margin - len);
            int n = Math.Max(1, Math.Min(count, (int)(span / len)));
            Random rng = new Random(12345);
            for (int i = 0; i < n; i++)
            {
                // Stratified: one jittered start per equal stratum.
                double s = margin + span * (i + 0.15 + 0.7 * rng.NextDouble()) / n;
                starts.Add(Math.Round(s, 3));
            }
            return starts;
        }

        private static double Clamp(double v, double lo, double hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }

        private static void Report(Action<string> status, string msg)
        {
            if (status != null) status(msg);
        }
    }
}
