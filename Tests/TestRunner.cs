using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32;
using MPVDialogueImprovement.Audio;
using MPVDialogueImprovement.Engine;
using MPVDialogueImprovement.Mkv;
using MPVDialogueImprovement.Mpv;
using MPVDialogueImprovement.Shell;

namespace MPVDialogueImprovement.Tests
{
    public static class TestRunner
    {
        private static int _passed;
        private static int _failed;
        private static string _tmp;

        public static int Main(string[] args)
        {
            _tmp = Path.Combine(Path.GetTempPath(), "MPVDialogueImprovementTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tmp);
            if (args.Length >= 2 && args[0] == "--analyze-wav")
            {
                // Debug helper: analyse a whole WAV as a single window.
                DialogueAnalysis d = DialogueAnalyzer.Analyze(args[1], null);
                LoudnessSummary s = d.Loudness;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0:0} s, {1} ch, source {2}, check: {3}\nintegrated {4:0.0} LUFS, LRA {5:0.0} LU (st p10 {6:0.0} / p95 {7:0.0}), max mom {8:0.0}, max st {9:0.0}\n" +
                    "dialogue {10:0.0}% at {11:0.0} LUFS, peak-over-dlg {12:+0.0}, exc6/10/15 {13:0}/{14:0}/{15:0} s/h, lowmask p90 {16:+0.0}, LFE re C {17:0.0}, TP {18:0.0}",
                    d.AnalyzedSeconds, d.Channels, d.Source, d.ChannelCheckNote, s.IntegratedLufs, s.LoudnessRangeLu, s.ShortTermP10, s.ShortTermP95,
                    s.MaxMomentaryLufs, s.MaxShortTermLufs, d.DialoguePercent, s.DialogueLufs, s.PeakOverDialogueLu,
                    s.Excursion6SecPerHour, s.Excursion10SecPerHour, s.Excursion15SecPerHour, d.LowEndMaskingP90Db, d.LfeRelativeToCenterDb, s.TruePeakDbtp));
                DbrStats b = d.BaselineDbr(true), c = d.EstimateDbr(1.0, 0.5, 0.0, true);
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "DBR ITU p10 {0:0.0} buried {1:0.0}% | C0/S-6 p10 {2:0.0} buried {3:0.0}%", b.P10, b.BuriedPercent, c.P10, c.BuriedPercent));
                return 0;
            }
            if (args.Length >= 3 && args[0] == "--scan-drc")
            {
                // Debug helper: time a full-file Dolby metadata / gain-track scan of one Matroska track.
                Stopwatch sw = Stopwatch.StartNew();
                Action<double> prog = delegate(double f) { Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  {0:0}% after {1:0} s", f * 100, sw.Elapsed.TotalSeconds)); };
                long tn = long.Parse(args[2], CultureInfo.InvariantCulture);
                DolbyMetadataProfile p = args.Length > 3 && args[3] == "seq"
                    ? DolbyMetadataScanner.ScanMatroska(args[1], tn, true, prog)
                    : DolbyMetadataScanner.ScanMatroskaParallel(MkvTrackParser.InspectFile(args[1]), tn, 8, prog);
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0}\n{1} gain points, last at {2:0.0} s, scan took {3:0.0} s",
                    p.Describe(), p.GainTrack.Count, p.GainTrack.Count > 0 ? p.GainTrack[p.GainTrack.Count - 1].Time : 0, sw.Elapsed.TotalSeconds));
                string cmd = Path.Combine(Path.GetTempPath(), "mpvdi_scan_test.cmd");
                Console.WriteLine("sendcmd lines: " + p.WriteSendCmdFile(cmd, 0));
                return 0;
            }
            bool integrationOnly = args.Length > 0 && args[0] == "--integration";
            try
            {
                if (!integrationOnly)
                {
                    RunTest("EbmlVintRoundTrip", TestEbmlVint);
                    RunTest("KWeightedLoudnessCalibration", TestLoudnessCalibration);
                    RunTest("WavChannelMaskRoles", TestWavRoles);
                    RunTest("Ac3AndEac3HeaderParsing", TestAc3Parsing);
                    RunTest("DialogueDetectionAndDbr", TestDialogueDetection);
                    RunTest("PlanAdvisorRanksHeavyDrcFirst", TestPlanAdvisor);
                    RunTest("FilterGraphBuilder", TestFilterGraph);
                    RunTest("WindowsCommandLineQuoting", TestCommandLineQuoting);
                    RunTest("MpvProbeJsonParsing", TestProbeJson);
                    RunTest("OpenWithExtensionDiscovery", TestOpenWithExtensionDiscovery);
                    RunTest("OpenWithRegistryRoundTrip", TestOpenWithRegistryRoundTrip);
                    RunTest("MpvRendersSmartGraphs", TestMpvRendersGraphs);
                }
                RunTest("Episode1EndToEnd", TestEpisode1Integration);
            }
            finally
            {
                try { Directory.Delete(_tmp, true); } catch { }
            }
            Console.WriteLine();
            Console.WriteLine(string.Format("Summary: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action body)
        {
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                body();
                _passed++;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "[PASS] {0} ({1:0.0}s)", name, sw.Elapsed.TotalSeconds));
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + ": " + ex.Message);
                Console.WriteLine(ex.StackTrace);
            }
        }

        private static void AssertTrue(bool cond, string msg)
        {
            if (!cond) throw new Exception("Assertion failed: " + msg);
        }

        private static void AssertNear(double actual, double expected, double tol, string what)
        {
            if (double.IsNaN(actual) || Math.Abs(actual - expected) > tol)
            {
                throw new Exception(string.Format(CultureInfo.InvariantCulture, "Assertion failed: {0} = {1:0.###}, expected {2:0.###} +/- {3}", what, actual, expected, tol));
            }
        }

        // ------------------------------------------------------------------ unit tests

        private static void TestEbmlVint()
        {
            long[] values = new long[] { 0, 1, 126, 127, 16382, 16383, 1000000 };
            foreach (long v in values)
            {
                byte[] encoded = EbmlReader.EncodeVintSize(v);
                int pos = 0;
                long decoded = EbmlReader.ReadVintSize(encoded, ref pos);
                AssertTrue(decoded == v && pos == encoded.Length, "VINT roundtrip failed for " + v);
            }
            byte[] uid = EbmlReader.EncodeUnsignedInt(3133000L);
            AssertTrue(EbmlReader.ParseUnsignedInt(uid, 0, uid.Length) == 3133000L, "UnsignedInt roundtrip failed");
        }

        private static void TestLoudnessCalibration()
        {
            // BS.1770: a 997 Hz sine at amplitude A on both stereo channels reads 20*log10(A) LUFS.
            int sr = 48000;
            string path = Path.Combine(_tmp, "sine.wav");
            WriteWav(path, sr, 2, 0, 10.0, delegate(int c, int i, double t) { return 0.1 * Math.Sin(2 * Math.PI * 997 * t); });
            DialogueAnalysis a = DialogueAnalyzer.Analyze(path, null);
            AssertNear(a.Loudness.IntegratedLufs, -20.0, 0.15, "integrated loudness of -20 dBFS sine");
            AssertNear(a.Loudness.LoudnessRangeLu, 0.0, 0.2, "LRA of steady sine");
            AssertNear(a.Loudness.TruePeakDbtp, -20.0, 0.2, "true peak of -20 dBFS sine");

            // 5.1: surround channels carry +1.41 weight, LFE none.
            string p51 = Path.Combine(_tmp, "sine51.wav");
            WriteWav(p51, sr, 6, 0x3F, 10.0, delegate(int c, int i, double t) { return c == 4 ? 0.1 * Math.Sin(2 * Math.PI * 997 * t) : (c == 3 ? 0.5 * Math.Sin(2 * Math.PI * 50 * t) : 0.0); });
            DialogueAnalysis b = DialogueAnalyzer.Analyze(p51, null);
            AssertNear(b.Loudness.IntegratedLufs, -20.0 - 3.01 + 10 * Math.Log10(1.41), 0.2, "single surround channel loudness");
        }

        private static void TestWavRoles()
        {
            SpeakerRole[] side = WavStream.ResolveRoles(6, 0x60F);
            AssertTrue(side[2] == SpeakerRole.FrontCenter && side[3] == SpeakerRole.Lfe && side[4] == SpeakerRole.SideLeft && side[5] == SpeakerRole.SideRight, "5.1(side) mask");
            SpeakerRole[] back = WavStream.ResolveRoles(6, 0x3F);
            AssertTrue(back[4] == SpeakerRole.BackLeft, "5.1 mask");
            // VLC's buggy 0x33 mask (4 bits for 6 channels) must fall back to the default layout, not be trusted.
            SpeakerRole[] vlc = WavStream.ResolveRoles(6, 0x33);
            AssertTrue(vlc[2] == SpeakerRole.FrontCenter, "inconsistent mask falls back to default order");
            AssertTrue(WavStream.ResolveRoles(1, 0)[0] == SpeakerRole.Mono, "mono");
        }

        private static void TestAc3Parsing()
        {
            AssertNear(Ac3Parser.ComprToDb(0x00), 0.0, 1e-9, "compr 0x00");
            AssertNear(Ac3Parser.ComprToDb(0xF0), -6.0206, 1e-3, "compr 0xF0 (X=-1)");
            AssertNear(Ac3Parser.ComprToDb(0x10), 6.0206, 1e-3, "compr 0x10 (X=+1)");

            // E-AC-3 independent frame: strmtyp 0, substream 0, frmsiz 767 (1536 bytes), fscod 0, numblkscod 3,
            // acmod 7, lfe 1, bsid 16, dialnorm 25, compre 1, compr 0xF0, no acmod0 fields, mixmdate 1,
            // dmixmod 2, ltrtcmixlev 4, lorocmixlev 2 (0 dB), ltrtsurmixlev 4, lorosurmixlev 6 (-6 dB).
            BitWriter w = new BitWriter();
            w.Put(0x0B77, 16); w.Put(0, 2); w.Put(0, 3); w.Put(767, 11); w.Put(0, 2); w.Put(3, 2);
            w.Put(7, 3); w.Put(1, 1); w.Put(16, 5); w.Put(25, 5); w.Put(1, 1); w.Put(0xF0, 8);
            w.Put(1, 1); w.Put(2, 2); w.Put(4, 3); w.Put(2, 3); w.Put(4, 3); w.Put(6, 3);
            byte[] frame = w.ToArray(1536);
            Ac3FrameInfo f;
            AssertTrue(Ac3Parser.TryParse(frame, 0, frame.Length, out f), "E-AC-3 parse");
            AssertTrue(f.IsEac3 && f.FrameBytes == 1536 && f.Samples == 1536 && f.SampleRate == 48000, "E-AC-3 framing");
            AssertTrue(f.Acmod == 7 && f.Lfe && f.Dialnorm == -25 && f.CompressionExists, "E-AC-3 bsi");
            AssertNear(f.ComprDb, -6.0206, 1e-3, "E-AC-3 compr");
            AssertTrue(f.HasMixMetadata, "mix metadata flag");
            AssertNear(f.LoRoCenterDb, 0.0, 1e-9, "LoRo center");
            AssertNear(f.LoRoSurroundDb, -6.0, 1e-9, "LoRo surround");

            // AC-3 48 kHz frmsizecod 28 (768 words), bsid 8, acmod 7: cmixlev 0 (-3), surmixlev 0 (-3), lfe, dialnorm 27, compre 1.
            BitWriter a = new BitWriter();
            a.Put(0x0B77, 16); a.Put(0, 16); a.Put(0, 2); a.Put(28, 6);
            a.Put(8, 5); a.Put(0, 3); a.Put(7, 3); a.Put(0, 2); a.Put(0, 2); a.Put(1, 1); a.Put(27, 5); a.Put(1, 1); a.Put(0x10, 8);
            byte[] af = a.ToArray(1536);
            AssertTrue(Ac3Parser.TryParse(af, 0, af.Length, out f), "AC-3 parse");
            AssertTrue(!f.IsEac3 && f.FrameBytes == 1536 && f.Dialnorm == -27 && f.CompressionExists, "AC-3 bsi");
            AssertNear(f.LoRoCenterDb, -3.0, 1e-9, "AC-3 cmixlev");
            AssertNear(f.ComprDb, 6.0206, 1e-3, "AC-3 compr");

            // Chained payload of two E-AC-3 frames.
            byte[] two = new byte[3072];
            Buffer.BlockCopy(frame, 0, two, 0, 1536);
            Buffer.BlockCopy(frame, 0, two, 1536, 1536);
            AssertTrue(Ac3Parser.ParsePayload(two, 0, two.Length).Count == 2, "payload chaining");
        }

        private static void TestDialogueDetection()
        {
            int sr = 48000;
            string path = Path.Combine(_tmp, "dlg51.wav");
            Random rng = new Random(7);
            double[] lpState = new double[6];
            // Centre: speech-like band noise gated at a ~4 Hz syllable rate in alternating 8 s talk / 8 s silence;
            // fronts/surrounds: steady low-heavy music bed.
            WriteWav(path, sr, 6, 0x3F, 48.0, delegate(int c, int i, double t)
            {
                double n = rng.NextDouble() * 2 - 1;
                if (c == 2)
                {
                    bool talking = ((int)(t / 8.0)) % 2 == 0;
                    double syl = Math.Max(0.0, Math.Sin(2 * Math.PI * 4.0 * t));
                    double carrier = Math.Sin(2 * Math.PI * 180 * t) + 0.6 * Math.Sin(2 * Math.PI * 900 * t + n) + 0.4 * Math.Sin(2 * Math.PI * 2200 * t);
                    return talking ? 0.12 * syl * syl * carrier : 0.0;
                }
                if (c == 3) return 0.2 * Math.Sin(2 * Math.PI * 45 * t);
                lpState[c] = 0.98 * lpState[c] + 0.02 * n;
                double tone = Math.Sin(2 * Math.PI * (110 + 55 * c) * t);
                return 0.03 * tone + 0.08 * lpState[c];
            });
            DialogueAnalysis a = DialogueAnalyzer.Analyze(path, null);
            AssertTrue(a.Source == DialogueSource.CenterChannel, "centre source expected");
            AssertTrue(a.DialogueFound, "dialogue should be found");
            AssertTrue(a.DialoguePercent > 25 && a.DialoguePercent < 70, "dialogue share near 50%, got " + a.DialoguePercent.ToString("0.0"));
            DbrStats baseDbr = a.BaselineDbr(true);
            DbrStats boosted = a.EstimateDbr(1.0, 0.5, 0.0, true);
            // +3 dB from the centre lift, plus up to +3 dB from surrounds -3 -> -6 dB (they dominate this bed's speech band).
            double gain = boosted.P50 - baseDbr.P50;
            AssertTrue(gain > 2.5 && gain < 6.6, "centre-weighted downmix raises median DBR by 3..6 dB, got " + gain.ToString("0.0"));
            AssertTrue(boosted.P10 > baseDbr.P10, "boost improves worst decile");
            AssertTrue(a.Loudness.DialogueLufs > -60 && a.Loudness.DialogueLufs < -10, "dialogue loudness sane");
        }

        private static void TestPlanAdvisor()
        {
            DialogueAnalysis a = SyntheticAnalysis();
            DolbyMetadataProfile dolby = new DolbyMetadataProfile();
            dolby.Codec = "E-AC-3";
            dolby.Frames = 100;
            dolby.FramesWithCompr = 100;
            dolby.ComprMinDb = -7;
            dolby.ComprMaxDb = 3;
            dolby.DialnormDb = -25;
            ProcessingPlan plan;
            List<OptionSuggestion> opts = PlanAdvisor.Suggest(a, dolby, OutputLayout.Stereo, out plan);
            AssertTrue(opts.Count == 3 && opts[0].Kind == ProcessingOptionKind.HeavyDrc && opts[0].Rank == 1, "heavy DRC is first");
            AssertTrue(opts[0].Available && opts[0].Recommended && plan.UseHeavyDrc, "heavy DRC recommended when detected");
            AssertTrue(plan.HeavyDrcViaGainTrack && !plan.HeavyDrcViaDecoder, "E-AC-3 uses gain track");
            AssertTrue(opts[1].Kind == ProcessingOptionKind.SmartDownmix && opts[1].Available, "downmix offered");

            ProcessingPlan noDolby;
            List<OptionSuggestion> opts2 = PlanAdvisor.Suggest(a, null, OutputLayout.Stereo, out noDolby);
            AssertTrue(!opts2[0].Available && !noDolby.UseHeavyDrc, "no heavy DRC without metadata");

            dolby.Codec = "AC-3";
            ProcessingPlan ac3;
            PlanAdvisor.Suggest(a, dolby, OutputLayout.Stereo, out ac3);
            AssertTrue(ac3.HeavyDrcViaDecoder, "AC-3 uses decoder heavy_compr");
            AssertTrue(MpvFilterBuilder.BuildMpvOptions(ac3).Contains("--ad-lavc-o=heavy_compr=1"), "decoder option emitted");
        }

        private static void TestFilterGraph()
        {
            ProcessingPlan p = new ProcessingPlan();
            p.Output = OutputLayout.Stereo;
            p.Source = DialogueSource.CenterChannel;
            p.SourceRoles = WavStream.DefaultLayout(6);
            p.UseSmartDownmix = true;
            p.UseSmartCompression = true;
            p.Downmix = new SmartDownmixSettings();
            p.Downmix.CenterGainDb = 0; p.Downmix.SurroundGainDb = -6; p.Downmix.LfeGainDb = double.NegativeInfinity;
            p.Downmix.DuckDepthDb = 6; p.Downmix.DuckRatio = 2.5; p.Downmix.DuckThresholdDbfs = -40; p.Downmix.DuckAttackMs = 40; p.Downmix.DuckReleaseMs = 450;
            p.Compression = new SmartCompressionSettings();
            p.Compression.ThresholdDbfs = -16; p.Compression.Ratio = 3; p.Compression.AttackMs = 15; p.Compression.ReleaseMs = 300; p.Compression.KneeDb = 4;
            p.LevelGainDb = 2.5;
            string g = MpvFilterBuilder.BuildGraph(p);
            AssertTrue(g.Contains("pan=stereo|c0=1*c2|c1=1*c2"), "centre fold-in: " + g);
            AssertTrue(g.Contains("c0=1*c0+0.5012*c4") && g.Contains("c1=1*c1+0.5012*c5"), "surrounds at -6 dB: " + g);
            AssertTrue(!g.Contains("*c3"), "LFE dropped from stereo bed");
            AssertTrue(g.Contains("sidechaincompress") && g.Contains("acompressor") && g.Contains("volume=2.5dB") && g.EndsWith("alimiter=limit=0.8913:attack=5:release=50:level=0"), "chain order");
            List<string> opts = MpvFilterBuilder.BuildMpvOptions(p);
            string af = opts.Find(delegate(string s) { return s.StartsWith("--af="); });
            int len = Encoding.UTF8.GetByteCount(g);
            AssertTrue(af == "--af=lavfi=graph=%" + len + "%" + g, "length-prefixed quoting");
        }

        private static void TestCommandLineQuoting()
        {
            string cmd = MpvRunner.BuildWindowsCommandLine(new string[] { "--aid=2", @"\\server\share\My Videos\ep 1.mkv", "a\"b" });
            AssertTrue(cmd == "--aid=2 \"\\\\server\\share\\My Videos\\ep 1.mkv\" \"a\\\"b\"", "Unexpected quoting: " + cmd);
        }

        private static void TestProbeJson()
        {
            string json = "{\"duration\":3600.5,\"tracks\":[{\"id\":1,\"type\":\"video\",\"codec\":\"hevc\"}," +
                          "{\"id\":1,\"type\":\"audio\",\"codec\":\"ac3\",\"lang\":\"ru\",\"default\":true,\"demux-channel-count\":6,\"demux-samplerate\":48000}," +
                          "{\"id\":2,\"type\":\"audio\",\"codec\":\"eac3\",\"lang\":\"en-US\",\"title\":\"Main\",\"default\":false,\"demux-channel-count\":6,\"demux-samplerate\":48000}]}";
            MkvFileInfo info = MpvRunner.ParseProbeJson(json, "x.mp4");
            AssertTrue(!info.IsMatroska && info.AudioTracks.Count == 2, "two audio tracks");
            AssertTrue(info.AudioTracks[1].CodecId == "A_EAC3" && info.AudioTracks[1].TrackNumber == 2 && info.AudioTracks[1].Channels == 6, "track 2 fields");
            AssertTrue(info.AudioTracks[0].IsDefault && !info.AudioTracks[1].IsDefault, "default flags");
            AssertNear(info.DurationSeconds, 3600.5, 1e-6, "duration");
        }

        private static void TestOpenWithExtensionDiscovery()
        {
            Dictionary<string, string> mockAssocs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            mockAssocs[".mkv"] = "VLC.mkv";
            mockAssocs[".mp4"] = "VLC.mp4";
            mockAssocs[".mp3"] = "VLC.mp3";
            mockAssocs[".m3u"] = "VLC.m3u";
            Dictionary<string, string> descs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            descs["VLC.mkv"] = "MKV Video File (VLC)";
            descs["VLC.mp4"] = "MP4 Video File (VLC)";
            List<string> resolved = OpenWithIntegration.ResolveVlcVideoExtensions(
                mockAssocs,
                delegate(string pid) { string d; return descs.TryGetValue(pid, out d) ? d : null; },
                delegate(string ext) { return null; });
            AssertTrue(resolved.Contains(".mkv") && resolved.Contains(".mp4"), "video extensions kept");
            AssertTrue(!resolved.Contains(".mp3") && !resolved.Contains(".m3u"), "audio/playlist excluded");
            List<string> fallback = OpenWithIntegration.ResolveVlcVideoExtensions(null, null, null);
            AssertTrue(fallback.Contains(".mkv") && fallback.Contains(".mp4"), "fallback list");
        }

        private static void TestOpenWithRegistryRoundTrip()
        {
            string testSubPath = @"Software\MPVDialogueImprovement_UnitTest_" + Guid.NewGuid().ToString("N");
            try
            {
                using (RegistryKey testRoot = Registry.CurrentUser.CreateSubKey(testSubPath))
                {
                    string exeA = @"C:\Tools\MPVDialogueImprovement\MPVDialogueImprovement.exe";
                    string[] exts = new string[] { ".mkv", ".mp4", ".avi" };
                    AssertTrue(!OpenWithIntegration.GetStatus(testRoot, exeA, exts).IsIntegrated, "initially not integrated");
                    AssertTrue(OpenWithIntegration.Integrate(testRoot, exeA, exts, false) == 3, "integrate 3");
                    OpenWithStatus st = OpenWithIntegration.GetStatus(testRoot, exeA, exts);
                    AssertTrue(st.IsIntegrated && st.MatchesCurrentExe && st.RegisteredExtensionCount == 3, "integrated");
                    AssertTrue(OpenWithIntegration.RemoveIntegration(testRoot, exts, false) == 3, "removed 3");
                    AssertTrue(!OpenWithIntegration.GetStatus(testRoot, exeA, exts).IsIntegrated, "clean");
                }
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(testSubPath, false);
            }
        }

        // ------------------------------------------------------------------ mpv-backed tests

        private static string FindMpvConsole()
        {
            string exe = MpvLocator.FindMpvExecutable();
            return exe == null ? null : MpvLocator.GetConsoleExecutable(exe);
        }

        private static void TestMpvRendersGraphs()
        {
            string mpv = FindMpvConsole();
            if (mpv == null)
            {
                Console.WriteLine("  (skipped: mpv not found)");
                return;
            }
            int sr = 48000;
            // 5.1 -> stereo smart downmix + compression + DRC gain track.
            string in51 = Path.Combine(_tmp, "g51.wav");
            WriteWav(in51, sr, 6, 0x3F, 8.0, delegate(int c, int i, double t) { return c == 2 ? 0.2 * Math.Sin(2 * Math.PI * 440 * t) : (c == 3 ? 0.0 : 0.05 * Math.Sin(2 * Math.PI * (200 + 100 * c) * t)); });
            ProcessingPlan p = new ProcessingPlan();
            p.Output = OutputLayout.Stereo;
            p.Source = DialogueSource.CenterChannel;
            p.SourceRoles = WavStream.DefaultLayout(6);
            p.UseSmartDownmix = true;
            p.UseSmartCompression = true;
            p.UseHeavyDrc = true;
            p.Dolby = new DolbyMetadataProfile();
            p.Dolby.Codec = "E-AC-3";
            p.Dolby.GainTrack.Add(new DrcGainPoint(0, 0));
            p.Dolby.GainTrack.Add(new DrcGainPoint(4, -12));
            p.Dolby.WriteSendCmdFile(Path.Combine(_tmp, MpvFilterBuilder.DrcCommandFileName), 0);
            p.Downmix = new SmartDownmixSettings();
            p.Downmix.CenterGainDb = 0; p.Downmix.SurroundGainDb = -6; p.Downmix.LfeGainDb = double.NegativeInfinity;
            p.Downmix.DuckDepthDb = 6; p.Downmix.DuckRatio = 2.5; p.Downmix.DuckThresholdDbfs = -30; p.Downmix.DuckAttackMs = 40; p.Downmix.DuckReleaseMs = 450;
            p.Compression = new SmartCompressionSettings();
            p.Compression.ThresholdDbfs = -20; p.Compression.Ratio = 3; p.Compression.AttackMs = 15; p.Compression.ReleaseMs = 300; p.Compression.KneeDb = 4;
            string out51 = Path.Combine(_tmp, "g51_out.wav");
            MpvRunner.RenderToWav(mpv, in51, 0, out51, "stereo", MpvFilterBuilder.BuildMpvOptions(p), _tmp, 120000);
            using (WavStream w = new WavStream(out51))
            {
                AssertTrue(w.Channels == 2, "stereo output");
            }

            // Gain track alone must reproduce the commanded -12 dB step exactly.
            ProcessingPlan drcOnly = p.Clone();
            drcOnly.UseSmartDownmix = false;
            drcOnly.UseSmartCompression = false;
            string outDrc = Path.Combine(_tmp, "gdrc_out.wav");
            MpvRunner.RenderToWav(mpv, in51, 0, outDrc, "stereo", MpvFilterBuilder.BuildMpvOptions(drcOnly), _tmp, 120000);
            double first = SegmentRmsDb(outDrc, 2, 1.0, 3.5), second = SegmentRmsDb(outDrc, 2, 5.0, 7.5);
            AssertNear(first - second, 12.0, 0.5, "DRC gain track step");

            // Stereo source -> centre focus (mid/side pan with negative terms).
            string inSt = Path.Combine(_tmp, "gst.wav");
            WriteWav(inSt, sr, 2, 0, 6.0, delegate(int c, int i, double t) { return 0.1 * Math.Sin(2 * Math.PI * 300 * t) + (c == 0 ? 0.05 : -0.05) * Math.Sin(2 * Math.PI * 700 * t); });
            ProcessingPlan ps = new ProcessingPlan();
            ps.Output = OutputLayout.Stereo;
            ps.Source = DialogueSource.MidSide;
            ps.SourceRoles = WavStream.DefaultLayout(2);
            ps.UseSmartDownmix = true;
            ps.Downmix = new SmartDownmixSettings();
            ps.Downmix.CenterGainDb = 0; ps.Downmix.SurroundGainDb = -60; ps.Downmix.DuckDepthDb = 0; ps.Downmix.DuckRatio = 2; ps.Downmix.DuckThresholdDbfs = 0; ps.Downmix.DuckAttackMs = 40; ps.Downmix.DuckReleaseMs = 400;
            string outSt = Path.Combine(_tmp, "gst_out.wav");
            MpvRunner.RenderToWav(mpv, inSt, 0, outSt, "stereo", MpvFilterBuilder.BuildMpvOptions(ps), _tmp, 120000);
            // With the side removed, L and R must be identical (pure mid).
            double l = SegmentRmsDb(outSt, 2, 1.0, 5.0, 0), r = SegmentRmsDb(outSt, 2, 1.0, 5.0, 1);
            AssertNear(l - r, 0.0, 0.1, "side removed -> L == R level");
            AssertNear(l, 20 * Math.Log10(0.1 / Math.Sqrt(2)), 0.5, "mid preserved");

            // 5.1 -> 5.1 smart centre path.
            ProcessingPlan p6 = p.Clone();
            p6.Output = OutputLayout.Surround51;
            p6.UseHeavyDrc = false;
            p6.Downmix.CenterGainDb = 3; p6.Downmix.SurroundGainDb = -3; p6.Downmix.LfeGainDb = -3;
            string out6 = Path.Combine(_tmp, "g6_out.wav");
            MpvRunner.RenderToWav(mpv, in51, 0, out6, "5.1", MpvFilterBuilder.BuildMpvOptions(p6), _tmp, 120000);
            using (WavStream w = new WavStream(out6))
            {
                AssertTrue(w.Channels == 6, "5.1 output");
            }
        }

        private static void TestEpisode1Integration()
        {
            // Optional end-to-end run on your own media: an MKV with an English E-AC-3 5.1 track.
            // Set MPVDI_REFERENCE_MEDIA to its path; the test is skipped when unset.
            string ep1 = Environment.GetEnvironmentVariable("MPVDI_REFERENCE_MEDIA");
            string mpv = FindMpvConsole();
            if (mpv == null || string.IsNullOrEmpty(ep1) || !File.Exists(ep1))
            {
                Console.WriteLine("  (skipped: set MPVDI_REFERENCE_MEDIA to an MKV with an English E-AC-3 5.1 track; needs mpv)");
                return;
            }
            MkvFileInfo info = AnalysisSession.InspectMedia(mpv, ep1);
            MkvAudioTrack eng = null;
            foreach (MkvAudioTrack t in info.AudioTracks) if (t.EffectiveLanguage.StartsWith("en")) eng = t;
            AssertTrue(eng != null && eng.CodecId == "A_EAC3" && eng.Channels == 6, "English E-AC-3 5.1 track");

            Stopwatch sw = Stopwatch.StartNew();
            TrackAnalysisResult r = AnalysisSession.Analyze(mpv, info, eng, OutputLayout.Stereo, -24.0, delegate(string s) { Console.WriteLine("    .. " + s); });
            try
            {
                Console.WriteLine(Report(r, sw.Elapsed.TotalSeconds));
                AssertTrue(r.Source.Source == DialogueSource.CenterChannel && r.Source.ChannelOrderVerified, "centre source, verified layout");
                AssertTrue(r.Source.DialogueFound && r.Source.DialoguePercent > 15, "dialogue found");
                AssertTrue(r.Dolby != null && r.Dolby.IsEac3 && r.Dolby.DialnormDb == -25 && r.Dolby.HeavyDrcDetected, "Dolby metadata: " + (r.Dolby == null ? "null" : r.Dolby.Describe()));
                AssertTrue(r.Options[0].Kind == ProcessingOptionKind.HeavyDrc && r.Options[0].Recommended, "heavy DRC offered first");
                AssertTrue(r.Options[1].Available, "downmix available");
                AssertTrue(r.Processed.Loudness.TruePeakDbtp <= -0.3, "processed true peak under ceiling");
                AssertNear(r.Processed.Loudness.DialogueLufs, -24.0, 1.5, "dialogue hits target");
                AssertTrue(r.Processed.PredictedDbr.BuriedPercent <= r.Baseline.PredictedDbr.BuriedPercent, "downmix does not worsen DBR");
            }
            finally
            {
                AnalysisSession.Cleanup(r);
            }
        }

        public static string Report(TrackAnalysisResult r, double seconds)
        {
            StringBuilder sb = new StringBuilder();
            DialogueAnalysis a = r.Source;
            LoudnessSummary b = r.Baseline.Loudness, p = r.Processed.Loudness;
            sb.AppendFormat(CultureInfo.InvariantCulture, "  analysed {0:0} s in {1} windows ({2:0.0} s wall), source {3}, dialogue {4:0.0}%, check: {5}\n",
                a.AnalyzedSeconds, a.WindowCount, seconds, a.Source, a.DialoguePercent, a.ChannelCheckNote);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  source: integrated {0:0.0} LUFS, LRA {1:0.0}, dialogue {2:0.0} LUFS, peak-over-dlg {3:+0.0}, exc10 {4:0} s/h, lowmask p90 {5:+0.0} dB, LFE re C {6:0.0} dB\n",
                a.Loudness.IntegratedLufs, a.Loudness.LoudnessRangeLu, a.Loudness.DialogueLufs, a.Loudness.PeakOverDialogueLu, a.Loudness.Excursion10SecPerHour, a.LowEndMaskingP90Db, a.LfeRelativeToCenterDb);
            sb.AppendFormat("  dolby: {0}\n", r.Dolby == null ? "n/a" : r.Dolby.Describe());
            foreach (OptionSuggestion o in r.Options)
            {
                sb.AppendFormat("  #{0} {1} [{2}{3}]\n      {4}\n      {5}\n", o.Rank, o.Title, o.Available ? "available" : "n/a", o.Recommended ? ", RECOMMENDED" : "", o.Reason, o.Prediction);
            }
            sb.AppendFormat("  plan: {0}\n", r.Processed.Plan.Describe());
            sb.AppendFormat(CultureInfo.InvariantCulture, "  baseline : dlg {0:0.0} LUFS, int {1:0.0}, LRA {2:0.0}, peak-over-dlg {3:+0.0}, exc6 {4:0} s/h, TP {5:0.0} dBTP, buried {6:0.0}%\n",
                b.DialogueLufs, b.IntegratedLufs, b.LoudnessRangeLu, b.PeakOverDialogueLu, b.Excursion6SecPerHour, b.TruePeakDbtp, r.Baseline.PredictedDbr.BuriedPercent);
            sb.AppendFormat(CultureInfo.InvariantCulture, "  processed: dlg {0:0.0} LUFS, int {1:0.0}, LRA {2:0.0}, peak-over-dlg {3:+0.0}, exc6 {4:0} s/h, TP {5:0.0} dBTP, buried {6:0.0}% ({7} pass)",
                p.DialogueLufs, p.IntegratedLufs, p.LoudnessRangeLu, p.PeakOverDialogueLu, p.Excursion6SecPerHour, p.TruePeakDbtp, r.Processed.PredictedDbr.BuriedPercent, r.Processed.RenderPasses);
            return sb.ToString();
        }

        // ------------------------------------------------------------------ helpers

        private static DialogueAnalysis SyntheticAnalysis()
        {
            string path = Path.Combine(_tmp, "adv51.wav");
            if (!File.Exists(path))
            {
                Random rng = new Random(3);
                WriteWav(path, 48000, 6, 0x3F, 30.0, delegate(int c, int i, double t)
                {
                    double n = rng.NextDouble() * 2 - 1;
                    if (c == 2)
                    {
                        double syl = Math.Max(0.0, Math.Sin(2 * Math.PI * 4.0 * t));
                        return 0.05 * syl * syl * (Math.Sin(2 * Math.PI * 900 * t + n) + Math.Sin(2 * Math.PI * 2100 * t));
                    }
                    if (c == 3) return 0.0;
                    return 0.03 * Math.Sin(2 * Math.PI * (600 + 150 * c) * t) + 0.01 * n;
                });
            }
            return DialogueAnalyzer.Analyze(path, null);
        }

        private delegate double SampleGen(int channel, int index, double t);

        private static void WriteWav(string path, int sr, int ch, uint mask, double seconds, SampleGen gen)
        {
            int frames = (int)(sr * seconds);
            using (FileStream fs = new FileStream(path, FileMode.Create))
            using (BinaryWriter w = new BinaryWriter(fs))
            {
                bool ext = mask != 0;
                int fmtLen = ext ? 40 : 16;
                int dataLen = frames * ch * 4;
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(4 + 8 + fmtLen + 8 + dataLen);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(fmtLen);
                w.Write((ushort)(ext ? 0xFFFE : 3));
                w.Write((ushort)ch);
                w.Write(sr);
                w.Write(sr * ch * 4);
                w.Write((ushort)(ch * 4));
                w.Write((ushort)32);
                if (ext)
                {
                    w.Write((ushort)22);
                    w.Write((ushort)32);
                    w.Write(mask);
                    w.Write(new Guid("00000003-0000-0010-8000-00aa00389b71").ToByteArray());
                }
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(dataLen);
                for (int i = 0; i < frames; i++)
                {
                    double t = (double)i / sr;
                    for (int c = 0; c < ch; c++) w.Write((float)gen(c, i, t));
                }
            }
        }

        private static double SegmentRmsDb(string path, int ch, double t0, double t1)
        {
            return SegmentRmsDb(path, ch, t0, t1, -1);
        }

        private static double SegmentRmsDb(string path, int ch, double t0, double t1, int onlyChannel)
        {
            using (WavStream w = new WavStream(path))
            {
                long f0 = (long)(t0 * w.SampleRate), f1 = (long)(t1 * w.SampleRate);
                w.SeekFrame(f0);
                double[] buf = new double[(int)(f1 - f0) * w.Channels];
                int got = w.Read(buf, (int)(f1 - f0));
                double sum = 0; long n = 0;
                for (int i = 0; i < got * w.Channels; i++)
                {
                    if (onlyChannel >= 0 && i % w.Channels != onlyChannel) continue;
                    sum += buf[i] * buf[i];
                    n++;
                }
                return 10 * Math.Log10(Math.Max(sum / Math.Max(1, n), 1e-15));
            }
        }

        private sealed class BitWriter
        {
            private readonly List<int> _bits = new List<int>();

            public void Put(int value, int n)
            {
                for (int i = n - 1; i >= 0; i--) _bits.Add((value >> i) & 1);
            }

            public byte[] ToArray(int size)
            {
                byte[] b = new byte[size];
                for (int i = 0; i < _bits.Count; i++)
                {
                    if (_bits[i] != 0) b[i >> 3] |= (byte)(0x80 >> (i & 7));
                }
                return b;
            }
        }
    }
}
