using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using MPVDialogueImprovement.Mkv;

namespace MPVDialogueImprovement.Audio
{
    /// <summary>Metadata of one AC-3 / E-AC-3 syncframe (ATSC A/52 BSI).</summary>
    public sealed class Ac3FrameInfo
    {
        public bool IsEac3;
        public int StreamType;       // E-AC-3 strmtyp (0 independent, 1 dependent, 2 AC-3 converted)
        public int SubstreamId;
        public int FrameBytes;
        public int SampleRate;
        public int Samples;          // PCM samples per channel carried by this frame
        public int Acmod;
        public bool Lfe;
        public int Dialnorm;         // dB (negative, -1..-31)
        public bool CompressionExists;
        public double ComprDb;       // heavy ("RF mode") DRC gain word in dB
        public bool HasMixMetadata;
        public double LoRoCenterDb = double.NaN;
        public double LoRoSurroundDb = double.NaN;

        public bool AdvancesTime { get { return !IsEac3 || (StreamType != 1 && SubstreamId == 0); } }
    }

    /// <summary>Bit reader over a byte array.</summary>
    internal sealed class BitReader
    {
        private readonly byte[] _b;
        private int _bit;
        private readonly int _endBit;

        public BitReader(byte[] b, int byteOffset, int byteLen)
        {
            _b = b;
            _bit = byteOffset * 8;
            _endBit = (byteOffset + byteLen) * 8;
        }

        public int Read(int n)
        {
            if (_bit + n > _endBit) throw new EndOfStreamException();
            int v = 0;
            for (int i = 0; i < n; i++)
            {
                v = (v << 1) | ((_b[_bit >> 3] >> (7 - (_bit & 7))) & 1);
                _bit++;
            }
            return v;
        }

        public bool Flag() { return Read(1) == 1; }
    }

    public static class Ac3Parser
    {
        private static readonly int[] Ac3Words48 = { 64, 64, 80, 80, 96, 96, 112, 112, 128, 128, 160, 160, 192, 192, 224, 224, 256, 256, 320, 320, 384, 384, 448, 448, 512, 512, 640, 640, 768, 768, 896, 896, 1024, 1024, 1152, 1152, 1280, 1280 };
        private static readonly int[] Ac3Words441 = { 69, 70, 87, 88, 104, 105, 121, 122, 139, 140, 174, 175, 208, 209, 243, 244, 278, 279, 348, 349, 417, 418, 487, 488, 557, 558, 696, 697, 835, 836, 975, 976, 1114, 1115, 1253, 1254, 1393, 1394 };
        private static readonly int[] Ac3Words32 = { 96, 96, 120, 120, 144, 144, 168, 168, 192, 192, 240, 240, 288, 288, 336, 336, 384, 384, 480, 480, 576, 576, 672, 672, 768, 768, 960, 960, 1152, 1152, 1344, 1344, 1536, 1536, 1728, 1728, 1920, 1920 };
        private static readonly double[] Eac3MixLevels = { 3.0, 1.5, 0.0, -1.5, -3.0, -4.5, -6.0, double.NegativeInfinity };

        /// <summary>Heavy-compression gain word to dB (A/52 7.7.1: X signed nibble, Y fraction).</summary>
        public static double ComprToDb(int compr)
        {
            int x = (compr >> 4) & 0xF;
            if (x >= 8) x -= 16;
            int y = compr & 0xF;
            return 20.0 * Math.Log10(Math.Pow(2.0, x + 1) * (16 + y) / 32.0);
        }

        public static bool TryParse(byte[] buf, int off, int avail, out Ac3FrameInfo info)
        {
            info = null;
            if (avail < 8 || buf[off] != 0x0B || buf[off + 1] != 0x77) return false;
            int bsid = buf[off + 5] >> 3;
            try
            {
                return bsid <= 10 ? ParseAc3(buf, off, avail, out info) : (bsid >= 11 && bsid <= 16 && ParseEac3(buf, off, avail, out info));
            }
            catch (EndOfStreamException)
            {
                info = null;
                return false;
            }
        }

        private static bool ParseAc3(byte[] buf, int off, int avail, out Ac3FrameInfo info)
        {
            info = null;
            int fscod = buf[off + 4] >> 6;
            int frmsizecod = buf[off + 4] & 0x3F;
            if (fscod == 3 || frmsizecod > 37) return false;
            int[] tbl = fscod == 0 ? Ac3Words48 : (fscod == 1 ? Ac3Words441 : Ac3Words32);
            Ac3FrameInfo f = new Ac3FrameInfo();
            f.FrameBytes = tbl[frmsizecod] * 2;
            f.SampleRate = fscod == 0 ? 48000 : (fscod == 1 ? 44100 : 32000);
            f.Samples = 1536;
            BitReader r = new BitReader(buf, off + 5, Math.Min(avail - 5, 16));
            r.Read(5); // bsid
            r.Read(3); // bsmod
            f.Acmod = r.Read(3);
            if ((f.Acmod & 1) != 0 && f.Acmod != 1)
            {
                int cmix = r.Read(2);
                f.LoRoCenterDb = cmix == 0 ? -3.0 : (cmix == 2 ? -6.0 : -4.5);
                f.HasMixMetadata = true;
            }
            if ((f.Acmod & 4) != 0)
            {
                int smix = r.Read(2);
                f.LoRoSurroundDb = smix == 0 ? -3.0 : (smix == 2 ? double.NegativeInfinity : -6.0);
                f.HasMixMetadata = true;
            }
            if (f.Acmod == 2) r.Read(2);
            f.Lfe = r.Flag();
            int dn = r.Read(5);
            f.Dialnorm = dn == 0 ? -31 : -dn;
            f.CompressionExists = r.Flag();
            if (f.CompressionExists) f.ComprDb = ComprToDb(r.Read(8));
            info = f;
            return true;
        }

        private static bool ParseEac3(byte[] buf, int off, int avail, out Ac3FrameInfo info)
        {
            info = null;
            BitReader r = new BitReader(buf, off + 2, Math.Min(avail - 2, 24));
            Ac3FrameInfo f = new Ac3FrameInfo();
            f.IsEac3 = true;
            f.StreamType = r.Read(2);
            f.SubstreamId = r.Read(3);
            f.FrameBytes = (r.Read(11) + 1) * 2;
            int fscod = r.Read(2);
            int blocks;
            if (fscod == 3)
            {
                int fscod2 = r.Read(2);
                if (fscod2 == 3) return false;
                f.SampleRate = fscod2 == 0 ? 24000 : (fscod2 == 1 ? 22050 : 16000);
                blocks = 6;
            }
            else
            {
                f.SampleRate = fscod == 0 ? 48000 : (fscod == 1 ? 44100 : 32000);
                int nbc = r.Read(2);
                blocks = nbc == 0 ? 1 : (nbc == 1 ? 2 : (nbc == 2 ? 3 : 6));
            }
            f.Samples = blocks * 256;
            f.Acmod = r.Read(3);
            f.Lfe = r.Flag();
            r.Read(5); // bsid
            int dn = r.Read(5);
            f.Dialnorm = dn == 0 ? -31 : -dn;
            f.CompressionExists = r.Flag();
            if (f.CompressionExists) f.ComprDb = ComprToDb(r.Read(8));
            if (f.Acmod == 0)
            {
                r.Read(5);
                if (r.Flag()) r.Read(8);
            }
            if (f.StreamType == 1 && r.Flag()) r.Read(16);
            if (r.Flag()) // mixmdate
            {
                if (f.Acmod > 2) r.Read(2);
                if ((f.Acmod & 1) != 0 && f.Acmod > 2)
                {
                    r.Read(3);
                    f.LoRoCenterDb = Eac3MixLevels[r.Read(3)];
                    f.HasMixMetadata = true;
                }
                if ((f.Acmod & 4) != 0)
                {
                    r.Read(3);
                    f.LoRoSurroundDb = Eac3MixLevels[Math.Max(3, r.Read(3))];
                    f.HasMixMetadata = true;
                }
            }
            info = f;
            return true;
        }

        /// <summary>Parses the chain of syncframes found in one container payload (lace headers are skipped by sync search).</summary>
        public static List<Ac3FrameInfo> ParsePayload(byte[] buf, int off, int len)
        {
            List<Ac3FrameInfo> frames = new List<Ac3FrameInfo>();
            int end = off + len;
            int p = off;
            while (p < end - 7)
            {
                if (buf[p] != 0x0B || buf[p + 1] != 0x77)
                {
                    p++;
                    continue;
                }
                Ac3FrameInfo f;
                if (!TryParse(buf, p, end - p, out f) || f.FrameBytes < 64)
                {
                    p++;
                    continue;
                }
                frames.Add(f);
                p += f.FrameBytes;
            }
            return frames;
        }
    }

    /// <summary>One point of a decoder DRC gain track (heavy compression word) on the media timeline.</summary>
    public struct DrcGainPoint
    {
        public double Time;
        public double GainDb;

        public DrcGainPoint(double time, double gainDb)
        {
            Time = time;
            GainDb = gainDb;
        }
    }

    /// <summary>
    /// Summary of the Dolby bitstream metadata found in a track: dialnorm, heavy-DRC ("RF mode") words and
    /// downmix levels, plus the per-frame heavy-DRC gain track when timestamps are known.
    /// </summary>
    public sealed class DolbyMetadataProfile
    {
        public string Codec { get; set; }
        public int Frames { get; set; }
        public int FramesWithCompr { get; set; }
        public double ComprMinDb { get; set; }
        public double ComprMaxDb { get; set; }
        public double ComprMeanDb { get; set; }
        public int DialnormDb { get; set; }
        public bool HasMixMetadata { get; set; }
        public double LoRoCenterDb { get; set; }
        public double LoRoSurroundDb { get; set; }
        public List<DrcGainPoint> GainTrack { get; set; }

        public DolbyMetadataProfile()
        {
            GainTrack = new List<DrcGainPoint>();
            LoRoCenterDb = double.NaN;
            LoRoSurroundDb = double.NaN;
        }

        public bool IsEac3 { get { return Codec == "E-AC-3"; } }

        /// <summary>Heavy DRC is usable when most frames carry compr words that actually vary or attenuate.</summary>
        public bool HeavyDrcDetected
        {
            get
            {
                return Frames >= 20 && FramesWithCompr >= Frames / 2 && (ComprMaxDb - ComprMinDb >= 0.5 || ComprMinDb <= -0.5);
            }
        }

        public string Describe()
        {
            if (Frames == 0) return "no AC-3/E-AC-3 frames found";
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture, "{0}, dialnorm {1} dB", Codec, DialnormDb);
            if (FramesWithCompr > 0)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, ", heavy-DRC words in {0:0}% of frames ({1:+0.0;-0.0} .. {2:+0.0;-0.0} dB, mean {3:+0.0;-0.0})",
                    100.0 * FramesWithCompr / Frames, ComprMinDb, ComprMaxDb, ComprMeanDb);
            }
            else
            {
                sb.Append(", no heavy-DRC words");
            }
            if (HasMixMetadata)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, ", Lo/Ro mix C {0} / S {1}", FormatDb(LoRoCenterDb), FormatDb(LoRoSurroundDb));
            }
            else
            {
                sb.Append(", no downmix metadata");
            }
            return sb.ToString();
        }

        private static string FormatDb(double v)
        {
            if (double.IsNaN(v)) return "n/a";
            if (double.IsNegativeInfinity(v)) return "off";
            return v.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " dB";
        }

        /// <summary>
        /// Gain (dB) per analysis block, from the gain track (sample-relative timestamps). Blocks without data get 0.
        /// </summary>
        public double[] GainPerBlock(DialogueAnalysis a)
        {
            double[] g = new double[a.Blocks];
            if (GainTrack.Count == 0) return g;
            int j = 0;
            for (int b = 0; b < a.Blocks; b++)
            {
                double t0 = a.BlockSampleTime(b), t1 = t0 + DialogueAnalyzer.BlockSeconds;
                while (j < GainTrack.Count - 1 && GainTrack[j + 1].Time <= t0) j++;
                double sum = 0; int n = 0;
                for (int k = j; k < GainTrack.Count && GainTrack[k].Time < t1; k++)
                {
                    sum += Math.Pow(10.0, GainTrack[k].GainDb / 10.0);
                    n++;
                }
                g[b] = n > 0 ? 10.0 * Math.Log10(sum / n) : (j < GainTrack.Count ? GainTrack[j].GainDb : 0.0);
            }
            return g;
        }

        /// <summary>
        /// Writes an FFmpeg sendcmd script that drives "volume@drc" with the heavy-DRC gains, using
        /// [t_i, t_i+1) intervals so seeking in either direction lands on the right gain.
        /// </summary>
        public int WriteSendCmdFile(string path, double extraGainDb)
        {
            List<DrcGainPoint> pts = new List<DrcGainPoint>();
            double last = double.NaN;
            foreach (DrcGainPoint p in GainTrack)
            {
                double g = p.GainDb + extraGainDb;
                if (!double.IsNaN(last) && Math.Abs(g - last) < 0.05) continue;
                pts.Add(new DrcGainPoint(p.Time, g));
                last = g;
            }
            using (StreamWriter w = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                for (int i = 0; i < pts.Count; i++)
                {
                    double t0 = i == 0 ? 0.0 : pts[i].Time;
                    string t1 = i + 1 < pts.Count ? pts[i + 1].Time.ToString("0.###", CultureInfo.InvariantCulture) : "86400";
                    double lin = Math.Pow(10.0, pts[i].GainDb / 20.0);
                    w.Write(t0.ToString("0.###", CultureInfo.InvariantCulture));
                    w.Write('-');
                    w.Write(t1);
                    w.Write(" [enter] volume@drc volume ");
                    w.Write(lin.ToString("0.######", CultureInfo.InvariantCulture));
                    w.Write(";\n");
                }
            }
            return pts.Count;
        }
    }

    public static class DolbyMetadataScanner
    {
        public static bool IsDolbyCodec(string mkvCodecId)
        {
            return mkvCodecId == "A_AC3" || mkvCodecId == "A_EAC3" || (mkvCodecId != null && mkvCodecId.StartsWith("A_AC3/"));
        }

        /// <summary>Scans a Matroska file (the extracted sample or the full source) for one track's Dolby metadata.</summary>
        public static DolbyMetadataProfile ScanMatroska(string path, long trackNumber, bool collectGainTrack, Action<double> progress)
        {
            Accumulator acc = new Accumulator(collectGainTrack);
            MkvBlockScanner.Scan(path, trackNumber, delegate(double t, byte[] block, int off, int len)
            {
                List<Ac3FrameInfo> frames = Ac3Parser.ParsePayload(block, off, len);
                double ft = t;
                foreach (Ac3FrameInfo f in frames)
                {
                    acc.Add(f, ft);
                    if (f.AdvancesTime && f.SampleRate > 0) ft += (double)f.Samples / f.SampleRate;
                }
                return true;
            }, progress);
            return acc.Finish();
        }

        /// <summary>
        /// Full-file scan split at cue-point cluster offsets and run concurrently. Over network shares the
        /// sequential scan is latency-bound (one round trip per skipped video frame), so parallel ranges help a lot.
        /// </summary>
        public static DolbyMetadataProfile ScanMatroskaParallel(MkvFileInfo info, long trackNumber, int workers, Action<double> progress)
        {
            List<long> offsets = new List<long>();
            if (info.FirstClusterOffset > 0) offsets.Add(info.FirstClusterOffset);
            foreach (MkvCuePoint c in info.CuePoints) offsets.Add(c.FileOffset);
            offsets.Sort();
            List<long> uniq = new List<long>();
            foreach (long o in offsets) if (uniq.Count == 0 || uniq[uniq.Count - 1] != o) uniq.Add(o);
            const int ranges = 64;
            if (uniq.Count < ranges)
            {
                return ScanMatroska(info.FilePath, trackNumber, true, progress);
            }

            long[] starts = new long[ranges + 1];
            for (int k = 0; k < ranges; k++) starts[k] = uniq[(int)((long)k * uniq.Count / ranges)];
            starts[ranges] = long.MaxValue;
            double scaleNs = info.TimecodeScaleNs > 0 ? info.TimecodeScaleNs : 1000000L;
            List<KeyValuePair<double, Ac3FrameInfo>>[] results = new List<KeyValuePair<double, Ac3FrameInfo>>[ranges];
            int done = 0;
            System.Threading.Tasks.ParallelOptions po = new System.Threading.Tasks.ParallelOptions();
            po.MaxDegreeOfParallelism = Math.Max(1, workers);
            System.Threading.Tasks.Parallel.For(0, ranges, po, delegate(int k)
            {
                List<KeyValuePair<double, Ac3FrameInfo>> list = new List<KeyValuePair<double, Ac3FrameInfo>>();
                MkvBlockScanner.ScanClusterRange(info.FilePath, trackNumber, (long)scaleNs, starts[k], starts[k + 1], delegate(double t, byte[] block, int off, int len)
                {
                    double ft = t;
                    foreach (Ac3FrameInfo f in Ac3Parser.ParsePayload(block, off, len))
                    {
                        list.Add(new KeyValuePair<double, Ac3FrameInfo>(ft, f));
                        if (f.AdvancesTime && f.SampleRate > 0) ft += (double)f.Samples / f.SampleRate;
                    }
                    return true;
                });
                results[k] = list;
                int d = System.Threading.Interlocked.Increment(ref done);
                if (progress != null) progress((double)d / ranges);
            });

            Accumulator acc = new Accumulator(true);
            foreach (List<KeyValuePair<double, Ac3FrameInfo>> list in results)
            {
                if (list == null) continue;
                foreach (KeyValuePair<double, Ac3FrameInfo> kv in list) acc.Add(kv.Value, kv.Key);
            }
            return acc.Finish();
        }

        /// <summary>
        /// Best-effort scan of raw file regions for chained AC-3/E-AC-3 syncframes (MP4/MOV/AVI/elementary streams).
        /// No timestamps, so no gain track.
        /// </summary>
        public static DolbyMetadataProfile ScanRawRegions(string path, int regions, int regionBytes)
        {
            Accumulator acc = new Accumulator(false);
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
            {
                long len = fs.Length;
                byte[] buf = new byte[regionBytes];
                for (int i = 0; i < regions; i++)
                {
                    long pos = (long)((len - regionBytes) * ((i + 0.5) / regions));
                    if (pos < 0) pos = 0;
                    fs.Seek(pos, SeekOrigin.Begin);
                    int got = fs.Read(buf, 0, buf.Length);
                    int p = 0;
                    while (p < got - 8)
                    {
                        Ac3FrameInfo f1, f2;
                        if (buf[p] == 0x0B && buf[p + 1] == 0x77 && Ac3Parser.TryParse(buf, p, got - p, out f1) &&
                            f1.FrameBytes >= 64 && p + f1.FrameBytes + 8 < got &&
                            Ac3Parser.TryParse(buf, p + f1.FrameBytes, got - p - f1.FrameBytes, out f2) && f2.IsEac3 == f1.IsEac3)
                        {
                            acc.Add(f1, 0);
                            p += f1.FrameBytes;
                        }
                        else
                        {
                            p++;
                        }
                    }
                }
            }
            return acc.Finish();
        }

        private sealed class Accumulator
        {
            private readonly bool _collect;
            private readonly DolbyMetadataProfile _p = new DolbyMetadataProfile();
            private readonly Dictionary<int, int> _dialnorms = new Dictionary<int, int>();
            private double _sum;
            private double _min = double.PositiveInfinity, _max = double.NegativeInfinity;
            private int _eac3, _ac3;

            public Accumulator(bool collect)
            {
                _collect = collect;
            }

            public void Add(Ac3FrameInfo f, double time)
            {
                if (!f.AdvancesTime) return;
                _p.Frames++;
                if (f.IsEac3) _eac3++; else _ac3++;
                int c;
                _dialnorms.TryGetValue(f.Dialnorm, out c);
                _dialnorms[f.Dialnorm] = c + 1;
                if (f.HasMixMetadata)
                {
                    _p.HasMixMetadata = true;
                    _p.LoRoCenterDb = f.LoRoCenterDb;
                    _p.LoRoSurroundDb = f.LoRoSurroundDb;
                }
                if (f.CompressionExists)
                {
                    _p.FramesWithCompr++;
                    _sum += f.ComprDb;
                    if (f.ComprDb < _min) _min = f.ComprDb;
                    if (f.ComprDb > _max) _max = f.ComprDb;
                }
                if (_collect)
                {
                    _p.GainTrack.Add(new DrcGainPoint(time, f.CompressionExists ? f.ComprDb : 0.0));
                }
            }

            public DolbyMetadataProfile Finish()
            {
                _p.Codec = _p.Frames == 0 ? "none" : (_eac3 >= _ac3 ? "E-AC-3" : "AC-3");
                int best = -31, bestCount = -1;
                foreach (KeyValuePair<int, int> kv in _dialnorms)
                {
                    if (kv.Value > bestCount) { best = kv.Key; bestCount = kv.Value; }
                }
                _p.DialnormDb = best;
                if (_p.FramesWithCompr > 0)
                {
                    _p.ComprMinDb = _min;
                    _p.ComprMaxDb = _max;
                    _p.ComprMeanDb = _sum / _p.FramesWithCompr;
                }
                _p.GainTrack.Sort(delegate(DrcGainPoint a, DrcGainPoint b) { return a.Time.CompareTo(b.Time); });
                return _p;
            }
        }
    }
}
