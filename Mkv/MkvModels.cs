using System;
using System.Collections.Generic;

namespace MPVDialogueImprovement.Mkv
{
    /// <summary>
    /// Metadata for a single Matroska audio track.
    /// </summary>
    public sealed class MkvAudioTrack
    {
        public int AudioIndex { get; set; }
        public long TrackNumber { get; set; }
        public ulong TrackUid { get; set; }
        public string CodecId { get; set; }
        public string Language { get; set; }
        public string LanguageIetf { get; set; }
        public string Name { get; set; }
        public double SampleRate { get; set; }
        public int Channels { get; set; }
        public int BitDepth { get; set; }
        public bool IsDefault { get; set; }
        public bool IsForced { get; set; }
        public byte[] RawTrackEntry { get; set; }

        public string EffectiveLanguage
        {
            get
            {
                if (!string.IsNullOrEmpty(LanguageIetf) && LanguageIetf != "und")
                {
                    return LanguageIetf;
                }
                if (!string.IsNullOrEmpty(Language) && Language != "und")
                {
                    return Language;
                }
                return "und";
            }
        }

        public string FriendlyCodec
        {
            get
            {
                if (string.IsNullOrEmpty(CodecId))
                {
                    return "Unknown";
                }
                if (CodecId == "A_EAC3") return "E-AC-3 (DD+)";
                if (CodecId == "A_AC3") return "AC-3 (Dolby)";
                if (CodecId == "A_DTS") return "DTS";
                if (CodecId.StartsWith("A_AAC")) return "AAC";
                if (CodecId == "A_TRUEHD") return "TrueHD";
                if (CodecId == "A_OPUS") return "Opus";
                if (CodecId == "A_VORBIS") return "Vorbis";
                if (CodecId == "A_FLAC") return "FLAC";
                if (CodecId.StartsWith("A_PCM")) return "PCM";
                return CodecId;
            }
        }

        public string FriendlyChannels
        {
            get
            {
                if (Channels == 1) return "Mono (1.0)";
                if (Channels == 2) return "Stereo (2.0)";
                if (Channels == 6) return "5.1 (6 ch)";
                if (Channels == 8) return "7.1 (8 ch)";
                return string.Format("{0} ch", Channels);
            }
        }

        public string DisplayLabel
        {
            get
            {
                string lang = EffectiveLanguage;
                string titlePart = string.IsNullOrEmpty(Name) ? string.Empty : (" - \"" + Name + "\"");
                string defPart = IsDefault ? " [Default]" : string.Empty;
                string ratePart = SampleRate > 0
                    ? string.Format(System.Globalization.CultureInfo.InvariantCulture, " ({0:0.#} kHz)", SampleRate / 1000.0)
                    : string.Empty;
                return string.Format("Track {0}: [{1}] {2} {3}{4}{5}{6}",
                    AudioIndex + 1,
                    lang,
                    FriendlyCodec,
                    FriendlyChannels,
                    ratePart,
                    titlePart,
                    defPart);
            }
        }

        public override string ToString()
        {
            return DisplayLabel;
        }
    }

    public sealed class MkvCuePoint
    {
        public long TimeTicks { get; set; }
        public long FileOffset { get; set; }
    }

    public sealed class SampleWindowInfo
    {
        public double SampleStartSeconds { get; set; }
        public double SampleEndSeconds { get; set; }
        public double SourceStartSeconds { get; set; }
        public double SourceEndSeconds { get; set; }
    }

    public sealed class MkvSampleExtraction
    {
        public string SampleMkvPath { get; set; }
        public double TotalExtractedSeconds { get; set; }
        public List<long> UsedClusterOffsets { get; set; }
        public List<SampleWindowInfo> Windows { get; set; }

        public MkvSampleExtraction()
        {
            UsedClusterOffsets = new List<long>();
            Windows = new List<SampleWindowInfo>();
        }
    }

    /// <summary>
    /// Parsed Matroska file container metadata required for track selection and fast audio sampling.
    /// </summary>
    public sealed class MkvFileInfo
    {
        public string FilePath { get; set; }
        public long FileSizeBytes { get; set; }
        public long TimecodeScaleNs { get; set; }
        public double DurationSeconds { get; set; }
        public byte[] RawEbmlHeader { get; set; }
        public byte[] RawInfoElement { get; set; }
        public long SegmentDataOffset { get; set; }
        public long FirstClusterOffset { get; set; }
        public List<MkvAudioTrack> AudioTracks { get; set; }
        public List<MkvCuePoint> CuePoints { get; set; }
        public bool IsMatroska { get; set; }

        public MkvFileInfo()
        {
            TimecodeScaleNs = 1000000L;
            AudioTracks = new List<MkvAudioTrack>();
            CuePoints = new List<MkvCuePoint>();
            IsMatroska = true;
        }
    }
}
