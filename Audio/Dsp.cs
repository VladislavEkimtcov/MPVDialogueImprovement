using System;

namespace MPVDialogueImprovement.Audio
{
    /// <summary>
    /// Direct-form-II-transposed biquad with RBJ cookbook designs and the ITU-R BS.1770 K-weighting stages.
    /// </summary>
    public sealed class Biquad
    {
        private readonly double _b0, _b1, _b2, _a1, _a2;
        private double _z1, _z2;

        public Biquad(double b0, double b1, double b2, double a1, double a2)
        {
            _b0 = b0; _b1 = b1; _b2 = b2; _a1 = a1; _a2 = a2;
        }

        public Biquad Clone()
        {
            return new Biquad(_b0, _b1, _b2, _a1, _a2);
        }

        public void Reset()
        {
            _z1 = 0.0;
            _z2 = 0.0;
        }

        public double Process(double x)
        {
            double y = _b0 * x + _z1;
            _z1 = _b1 * x - _a1 * y + _z2;
            _z2 = _b2 * x - _a2 * y;
            return y;
        }

        public static Biquad LowPass(double fs, double f0, double q)
        {
            double w0 = 2.0 * Math.PI * Clamp(f0, 10.0, fs * 0.45) / fs;
            double cw = Math.Cos(w0), alpha = Math.Sin(w0) / (2.0 * q);
            double a0 = 1.0 + alpha;
            return new Biquad((1.0 - cw) * 0.5 / a0, (1.0 - cw) / a0, (1.0 - cw) * 0.5 / a0, -2.0 * cw / a0, (1.0 - alpha) / a0);
        }

        public static Biquad HighPass(double fs, double f0, double q)
        {
            double w0 = 2.0 * Math.PI * Clamp(f0, 10.0, fs * 0.45) / fs;
            double cw = Math.Cos(w0), alpha = Math.Sin(w0) / (2.0 * q);
            double a0 = 1.0 + alpha;
            return new Biquad((1.0 + cw) * 0.5 / a0, -(1.0 + cw) / a0, (1.0 + cw) * 0.5 / a0, -2.0 * cw / a0, (1.0 - alpha) / a0);
        }

        /// <summary>BS.1770-4 stage 1: high-shelf pre-filter (head effects), valid at any sample rate.</summary>
        public static Biquad KWeightShelf(double fs)
        {
            const double f0 = 1681.974450955533;
            const double gainDb = 3.999843853973347;
            const double q = 0.7071752369554196;
            double k = Math.Tan(Math.PI * f0 / fs);
            double vh = Math.Pow(10.0, gainDb / 20.0);
            double vb = Math.Pow(vh, 0.4996667741545416);
            double a0 = 1.0 + k / q + k * k;
            return new Biquad(
                (vh + vb * k / q + k * k) / a0,
                2.0 * (k * k - vh) / a0,
                (vh - vb * k / q + k * k) / a0,
                2.0 * (k * k - 1.0) / a0,
                (1.0 - k / q + k * k) / a0);
        }

        /// <summary>BS.1770-4 stage 2: RLB high-pass, valid at any sample rate.</summary>
        public static Biquad KWeightHighPass(double fs)
        {
            const double f0 = 38.13547087602444;
            const double q = 0.5003270373238773;
            double k = Math.Tan(Math.PI * f0 / fs);
            double den = 1.0 + k / q + k * k;
            return new Biquad(1.0, -2.0, 1.0, 2.0 * (k * k - 1.0) / den, (1.0 - k / q + k * k) / den);
        }

        private static double Clamp(double v, double lo, double hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }
    }

    /// <summary>
    /// Per-channel filter bank used by the analyzer: K-weighted, speech band (300-3400 Hz, 4th order each side)
    /// and low band (&lt; 200 Hz, 4th order).
    /// </summary>
    public sealed class ChannelFilterBank
    {
        private readonly Biquad _k1, _k2;
        private readonly Biquad _v1, _v2, _v3, _v4;
        private readonly Biquad _l1, _l2;

        public ChannelFilterBank(double fs)
        {
            _k1 = Biquad.KWeightShelf(fs);
            _k2 = Biquad.KWeightHighPass(fs);
            _v1 = Biquad.HighPass(fs, 300.0, 0.5412);
            _v2 = Biquad.HighPass(fs, 300.0, 1.3066);
            _v3 = Biquad.LowPass(fs, 3400.0, 0.5412);
            _v4 = Biquad.LowPass(fs, 3400.0, 1.3066);
            _l1 = Biquad.LowPass(fs, 200.0, 0.5412);
            _l2 = Biquad.LowPass(fs, 200.0, 1.3066);
        }

        public void Reset()
        {
            _k1.Reset(); _k2.Reset();
            _v1.Reset(); _v2.Reset(); _v3.Reset(); _v4.Reset();
            _l1.Reset(); _l2.Reset();
        }

        public void Process(double x, out double k, out double voice, out double low)
        {
            k = _k2.Process(_k1.Process(x));
            voice = _v4.Process(_v3.Process(_v2.Process(_v1.Process(x))));
            low = _l2.Process(_l1.Process(x));
        }
    }

    /// <summary>
    /// 4x oversampled true-peak meter (windowed-sinc polyphase interpolator, 48 taps per phase).
    /// </summary>
    public sealed class TruePeakMeter
    {
        private const int Phases = 4;
        private const int TapsPerPhase = 12;
        private static readonly double[][] Coeffs = BuildCoeffs();
        private readonly double[][] _hist;
        private readonly int[] _pos;
        private double _peak;

        public TruePeakMeter(int channels)
        {
            _hist = new double[channels][];
            _pos = new int[channels];
            for (int c = 0; c < channels; c++)
            {
                _hist[c] = new double[TapsPerPhase];
            }
        }

        public double PeakLinear { get { return _peak; } }

        public double PeakDbtp { get { return 20.0 * Math.Log10(Math.Max(_peak, 1e-12)); } }

        public void Reset()
        {
            for (int c = 0; c < _hist.Length; c++)
            {
                Array.Clear(_hist[c], 0, TapsPerPhase);
                _pos[c] = 0;
            }
        }

        public void Process(int channel, double x)
        {
            double[] h = _hist[channel];
            int p = _pos[channel];
            h[p] = x;
            p = (p + 1) % TapsPerPhase;
            _pos[channel] = p;
            double ax = Math.Abs(x);
            if (ax > _peak) _peak = ax;
            // Even tap count: phases sit at 1/8, 3/8, 5/8, 7/8 between input samples.
            for (int ph = 0; ph < Phases; ph++)
            {
                double[] cf = Coeffs[ph];
                double acc = 0.0;
                int idx = p;
                for (int t = 0; t < TapsPerPhase; t++)
                {
                    acc += cf[t] * h[idx];
                    idx++;
                    if (idx == TapsPerPhase) idx = 0;
                }
                double a = Math.Abs(acc);
                if (a > _peak) _peak = a;
            }
        }

        private static double[][] BuildCoeffs()
        {
            int total = Phases * TapsPerPhase;
            double[][] c = new double[Phases][];
            for (int ph = 0; ph < Phases; ph++)
            {
                c[ph] = new double[TapsPerPhase];
            }
            double center = (total - 1) / 2.0;
            for (int n = 0; n < total; n++)
            {
                double t = (n - center) / Phases;
                double sinc = Math.Abs(t) < 1e-9 ? 1.0 : Math.Sin(Math.PI * t) / (Math.PI * t);
                double w = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * (n + 0.5) / total);
                int ph = n % Phases;
                int tap = n / Phases;
                c[ph][tap] = sinc * w;
            }
            // Normalise each phase to unity DC gain; history is oldest-first so reverse taps.
            for (int ph = 0; ph < Phases; ph++)
            {
                double sum = 0.0;
                for (int t = 0; t < TapsPerPhase; t++) sum += c[ph][t];
                for (int t = 0; t < TapsPerPhase; t++) c[ph][t] /= sum;
                Array.Reverse(c[ph]);
            }
            return c;
        }
    }
}
