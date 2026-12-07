using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MPVDialogueImprovement.Audio
{
    public enum SpeakerRole
    {
        Unknown,
        Mono,
        FrontLeft,
        FrontRight,
        FrontCenter,
        Lfe,
        BackLeft,
        BackRight,
        FrontLeftCenter,
        FrontRightCenter,
        BackCenter,
        SideLeft,
        SideRight,
        Top
    }

    /// <summary>
    /// Streaming reader for PCM / IEEE-float WAV (incl. WAVE_FORMAT_EXTENSIBLE) that exposes the
    /// speaker role of every channel from dwChannelMask (falling back to FFmpeg default layouts).
    /// </summary>
    public sealed class WavStream : IDisposable
    {
        private readonly FileStream _fs;
        private readonly long _dataStart;
        private readonly long _dataLength;
        private readonly int _bytesPerSample;
        private readonly bool _isFloat;
        private byte[] _buf = new byte[0];

        public int SampleRate { get; private set; }
        public int Channels { get; private set; }
        public int BitsPerSample { get; private set; }
        public uint ChannelMask { get; private set; }
        public SpeakerRole[] Roles { get; private set; }
        public long TotalFrames { get; private set; }

        public double DurationSeconds
        {
            get { return SampleRate > 0 ? (double)TotalFrames / SampleRate : 0.0; }
        }

        public WavStream(string path)
        {
            _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
            try
            {
                BinaryReader br = new BinaryReader(_fs, Encoding.ASCII);
                if (new string(br.ReadChars(4)) != "RIFF") throw new InvalidDataException("Not a RIFF WAV file.");
                br.ReadUInt32();
                if (new string(br.ReadChars(4)) != "WAVE") throw new InvalidDataException("Not a WAVE file.");

                ushort tag = 0;
                bool haveFmt = false;
                while (_fs.Position + 8 <= _fs.Length)
                {
                    string id = new string(br.ReadChars(4));
                    uint size = br.ReadUInt32();
                    long next = _fs.Position + size + (size & 1U);
                    if (id == "fmt ")
                    {
                        tag = br.ReadUInt16();
                        Channels = br.ReadUInt16();
                        SampleRate = (int)br.ReadUInt32();
                        br.ReadUInt32();
                        br.ReadUInt16();
                        BitsPerSample = br.ReadUInt16();
                        if (tag == 0xFFFE && size >= 40)
                        {
                            br.ReadUInt16();
                            br.ReadUInt16();
                            ChannelMask = br.ReadUInt32();
                            tag = br.ReadUInt16();
                        }
                        haveFmt = true;
                    }
                    else if (id == "data")
                    {
                        _dataStart = _fs.Position;
                        // mpv/ffmpeg may leave size 0 or 0xFFFFFFFF when streaming; trust the file length then.
                        long avail = _fs.Length - _dataStart;
                        _dataLength = (size == 0 || size == 0xFFFFFFFFu || size > avail) ? avail : size;
                        break;
                    }
                    if (next > _fs.Length) break;
                    _fs.Seek(next, SeekOrigin.Begin);
                }
                if (!haveFmt || _dataStart == 0 || Channels <= 0 || SampleRate <= 0)
                {
                    throw new InvalidDataException("WAV missing fmt or data chunk.");
                }
                _isFloat = tag == 3;
                if (tag != 1 && tag != 3) throw new InvalidDataException("Unsupported WAV format tag " + tag + ".");
                if (_isFloat && BitsPerSample != 32 && BitsPerSample != 64) throw new InvalidDataException("Unsupported float width.");
                if (!_isFloat && BitsPerSample != 16 && BitsPerSample != 24 && BitsPerSample != 32) throw new InvalidDataException("Unsupported PCM width.");
                _bytesPerSample = BitsPerSample / 8;
                TotalFrames = _dataLength / (_bytesPerSample * Channels);
                Roles = ResolveRoles(Channels, ChannelMask);
                _fs.Seek(_dataStart, SeekOrigin.Begin);
            }
            catch
            {
                _fs.Dispose();
                throw;
            }
        }

        public void SeekFrame(long frame)
        {
            frame = Math.Max(0, Math.Min(frame, TotalFrames));
            _fs.Seek(_dataStart + frame * _bytesPerSample * Channels, SeekOrigin.Begin);
        }

        /// <summary>Reads up to maxFrames interleaved frames into dest (length >= maxFrames*Channels). Returns frames read.</summary>
        public int Read(double[] dest, int maxFrames)
        {
            int stride = _bytesPerSample * Channels;
            int want = maxFrames * stride;
            if (_buf.Length < want) _buf = new byte[want];
            int got = 0;
            while (got < want)
            {
                int n = _fs.Read(_buf, got, want - got);
                if (n <= 0) break;
                got += n;
            }
            int frames = got / stride;
            int count = frames * Channels;
            int off = 0;
            for (int i = 0; i < count; i++, off += _bytesPerSample)
            {
                dest[i] = Decode(off);
            }
            return frames;
        }

        private double Decode(int off)
        {
            byte[] b = _buf;
            if (_isFloat)
            {
                return _bytesPerSample == 4 ? BitConverter.ToSingle(b, off) : BitConverter.ToDouble(b, off);
            }
            switch (_bytesPerSample)
            {
                case 2:
                    return (short)(b[off] | (b[off + 1] << 8)) / 32768.0;
                case 3:
                    int v = b[off] | (b[off + 1] << 8) | (b[off + 2] << 16);
                    if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                    return v / 8388608.0;
                default:
                    return BitConverter.ToInt32(b, off) / 2147483648.0;
            }
        }

        public static SpeakerRole[] ResolveRoles(int channels, uint mask)
        {
            SpeakerRole[] roles = new SpeakerRole[channels];
            List<SpeakerRole> fromMask = new List<SpeakerRole>();
            if (mask != 0)
            {
                SpeakerRole[] bitRoles = new SpeakerRole[]
                {
                    SpeakerRole.FrontLeft, SpeakerRole.FrontRight, SpeakerRole.FrontCenter, SpeakerRole.Lfe,
                    SpeakerRole.BackLeft, SpeakerRole.BackRight, SpeakerRole.FrontLeftCenter, SpeakerRole.FrontRightCenter,
                    SpeakerRole.BackCenter, SpeakerRole.SideLeft, SpeakerRole.SideRight
                };
                for (int bit = 0; bit < 18; bit++)
                {
                    if ((mask & (1u << bit)) != 0)
                    {
                        fromMask.Add(bit < bitRoles.Length ? bitRoles[bit] : SpeakerRole.Top);
                    }
                }
            }
            if (fromMask.Count == channels)
            {
                for (int i = 0; i < channels; i++) roles[i] = fromMask[i];
                return roles;
            }
            SpeakerRole[] def = DefaultLayout(channels);
            for (int i = 0; i < channels; i++) roles[i] = i < def.Length ? def[i] : SpeakerRole.Unknown;
            return roles;
        }

        /// <summary>FFmpeg native default layouts for a channel count.</summary>
        public static SpeakerRole[] DefaultLayout(int channels)
        {
            switch (channels)
            {
                case 1: return new SpeakerRole[] { SpeakerRole.Mono };
                case 2: return new SpeakerRole[] { SpeakerRole.FrontLeft, SpeakerRole.FrontRight };
                case 3: return new SpeakerRole[] { SpeakerRole.FrontLeft, SpeakerRole.FrontRight, SpeakerRole.FrontCenter };
                case 4: return new SpeakerRole[] { SpeakerRole.FrontLeft, SpeakerRole.FrontRight, SpeakerRole.BackLeft, SpeakerRole.BackRight };
                case 5: return new SpeakerRole[] { SpeakerRole.FrontLeft, SpeakerRole.FrontRight, SpeakerRole.FrontCenter, SpeakerRole.BackLeft, SpeakerRole.BackRight };
                case 6: return new SpeakerRole[] { SpeakerRole.FrontLeft, SpeakerRole.FrontRight, SpeakerRole.FrontCenter, SpeakerRole.Lfe, SpeakerRole.BackLeft, SpeakerRole.BackRight };
                case 7: return new SpeakerRole[] { SpeakerRole.FrontLeft, SpeakerRole.FrontRight, SpeakerRole.FrontCenter, SpeakerRole.Lfe, SpeakerRole.BackCenter, SpeakerRole.SideLeft, SpeakerRole.SideRight };
                case 8: return new SpeakerRole[] { SpeakerRole.FrontLeft, SpeakerRole.FrontRight, SpeakerRole.FrontCenter, SpeakerRole.Lfe, SpeakerRole.BackLeft, SpeakerRole.BackRight, SpeakerRole.SideLeft, SpeakerRole.SideRight };
                default: return new SpeakerRole[0];
            }
        }

        public void Dispose()
        {
            _fs.Dispose();
        }
    }
}
