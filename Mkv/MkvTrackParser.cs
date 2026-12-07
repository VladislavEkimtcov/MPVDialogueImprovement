using System;
using System.Collections.Generic;
using System.IO;

namespace MPVDialogueImprovement.Mkv
{
    /// <summary>
    /// Reads Matroska/EBML track headers, Cue points, and extracts fast audio-only sample MKVs
    /// by seek-skipping non-target blocks.
    /// </summary>
    public static class MkvTrackParser
    {
        private const long IdEbml = 0x1A45DFA3L;
        private const long IdDocType = 0x4282L;
        private const long IdSegment = 0x18538067L;
        private const long IdSeekHead = 0x114D9B74L;
        private const long IdSeek = 0x4DBBL;
        private const long IdSeekId = 0x53ABL;
        private const long IdSeekPosition = 0x53ACL;
        private const long IdInfo = 0x1549A966L;
        private const long IdTimecodeScale = 0x2AD7B1L;
        private const long IdDuration = 0x4489L;
        private const long IdTracks = 0x1654AE6BL;
        private const long IdTrackEntry = 0xAEL;
        private const long IdTrackNumber = 0xD7L;
        private const long IdTrackUid = 0x73C5L;
        private const long IdTrackType = 0x83L;
        private const long IdFlagDefault = 0x88L;
        private const long IdFlagForced = 0x55AAL;
        private const long IdCodecId = 0x86L;
        private const long IdName = 0x536EL;
        private const long IdLanguage = 0x22B59CL;
        private const long IdLanguageIetf = 0x22B59DL;
        private const long IdAudio = 0xE1L;
        private const long IdSamplingFrequency = 0xB5L;
        private const long IdChannels = 0x9FL;
        private const long IdBitDepth = 0x6264L;
        private const long IdCues = 0x1C53BB6BL;
        private const long IdCuePoint = 0xBBL;
        private const long IdCueTime = 0xB3L;
        private const long IdCueTrackPositions = 0xB7L;
        private const long IdCueClusterPosition = 0xF1L;
        private const long IdCluster = 0x1F43B675L;
        private const long IdClusterTimecode = 0xE7L;
        private const long IdSimpleBlock = 0xA3L;
        private const long IdBlockGroup = 0xA0L;
        private const long IdBlock = 0xA1L;

        public static MkvFileInfo InspectFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                throw new FileNotFoundException("MKV file not found.", path);
            }

            MkvFileInfo info = new MkvFileInfo();
            info.FilePath = path;

            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536))
            {
                info.FileSizeBytes = fs.Length;

                byte[] idRaw;
                byte[] szRaw;
                long ebmlId = EbmlReader.ReadElementId(fs, out idRaw);
                if (ebmlId != IdEbml)
                {
                    throw new InvalidDataException("Not a valid EBML / Matroska file.");
                }
                long ebmlSize = EbmlReader.ReadVintSize(fs, out szRaw);
                if (ebmlSize < 0 || ebmlSize > 1024 * 1024)
                {
                    throw new InvalidDataException("Invalid EBML header size.");
                }
                byte[] ebmlBody = new byte[ebmlSize];
                EbmlReader.ReadExact(fs, ebmlBody, 0, (int)ebmlSize);
                ValidateDocType(ebmlBody);

                byte[] fullEbml = new byte[idRaw.Length + szRaw.Length + ebmlBody.Length];
                Buffer.BlockCopy(idRaw, 0, fullEbml, 0, idRaw.Length);
                Buffer.BlockCopy(szRaw, 0, fullEbml, idRaw.Length, szRaw.Length);
                Buffer.BlockCopy(ebmlBody, 0, fullEbml, idRaw.Length + szRaw.Length, ebmlBody.Length);
                info.RawEbmlHeader = fullEbml;

                long segId = EbmlReader.ReadElementId(fs, out idRaw);
                if (segId != IdSegment)
                {
                    throw new InvalidDataException("Missing Matroska Segment element.");
                }
                EbmlReader.ReadVintSize(fs, out szRaw);
                info.SegmentDataOffset = fs.Position;

                List<long> seekHeadOffsets = new List<long>();
                Dictionary<long, long> seekMap = new Dictionary<long, long>();
                bool seenFirstCluster = false;

                while (fs.Position < fs.Length)
                {
                    long elemPos = fs.Position;
                    long eid = EbmlReader.ReadElementId(fs, out idRaw);
                    if (eid < 0)
                    {
                        break;
                    }
                    long esize = EbmlReader.ReadVintSize(fs, out szRaw);
                    if (eid == IdCluster)
                    {
                        if (!seenFirstCluster)
                        {
                            info.FirstClusterOffset = elemPos;
                            seenFirstCluster = true;
                        }
                        break;
                    }
                    if (esize < 0 || esize > 32 * 1024 * 1024)
                    {
                        break;
                    }

                    if (eid == IdSeekHead || eid == IdInfo || eid == IdTracks || eid == IdCues)
                    {
                        byte[] body = new byte[esize];
                        EbmlReader.ReadExact(fs, body, 0, (int)esize);
                        if (eid == IdSeekHead)
                        {
                            ParseSeekHead(body, info.SegmentDataOffset, seekMap, seekHeadOffsets);
                        }
                        else if (eid == IdInfo)
                        {
                            info.RawInfoElement = WrapElement(idRaw, szRaw, body);
                            ParseInfo(body, info);
                        }
                        else if (eid == IdTracks)
                        {
                            ParseTracks(body, info);
                        }
                        else if (eid == IdCues)
                        {
                            ParseCues(body, info.SegmentDataOffset, info.CuePoints);
                        }
                    }
                    else
                    {
                        fs.Seek(esize, SeekOrigin.Current);
                    }
                }

                // Follow any secondary SeekHeads if Info, Tracks, or Cues are not yet found.
                foreach (long shPos in seekHeadOffsets)
                {
                    if (shPos > 0 && shPos < fs.Length)
                    {
                        ReadSeekTarget(fs, shPos, info.SegmentDataOffset, seekMap, null);
                    }
                }

                if (info.RawInfoElement == null && seekMap.ContainsKey(IdInfo))
                {
                    byte[] body;
                    byte[] rawEl = ReadElementBytesAt(fs, seekMap[IdInfo], IdInfo, out body);
                    if (rawEl != null)
                    {
                        info.RawInfoElement = rawEl;
                        ParseInfo(body, info);
                    }
                }

                if (info.AudioTracks.Count == 0 && seekMap.ContainsKey(IdTracks))
                {
                    byte[] body;
                    if (ReadElementBytesAt(fs, seekMap[IdTracks], IdTracks, out body) != null)
                    {
                        ParseTracks(body, info);
                    }
                }

                if (info.CuePoints.Count == 0 && seekMap.ContainsKey(IdCues))
                {
                    byte[] body;
                    if (ReadElementBytesAt(fs, seekMap[IdCues], IdCues, out body) != null)
                    {
                        ParseCues(body, info.SegmentDataOffset, info.CuePoints);
                    }
                }

                // Fallback if file has no Cues: index Cluster headers directly.
                if (info.CuePoints.Count == 0 && info.FirstClusterOffset > 0)
                {
                    ScanClusterHeaders(fs, info.FirstClusterOffset, info.CuePoints);
                }

                // If Duration wasn't in Info, approximate from last Cue point.
                if (info.DurationSeconds <= 0 && info.CuePoints.Count > 0)
                {
                    long lastTicks = info.CuePoints[info.CuePoints.Count - 1].TimeTicks;
                    info.DurationSeconds = lastTicks * (info.TimecodeScaleNs / 1000000000.0);
                }
            }

            return info;
        }

        /// <summary>
        /// Extracts evenly distributed short audio-only windows from the MKV into a compact temporary MKV
        /// containing only the selected audio track, seek-skipping video/subtitle payloads.
        /// </summary>
        public static double ExtractAudioSampleMkv(
            MkvFileInfo info,
            MkvAudioTrack track,
            string outputMkvPath,
            int maxWindows,
            int windowDurationMs)
        {
            MkvSampleExtraction res = ExtractAudioSampleWithWindows(info, track, outputMkvPath, maxWindows, windowDurationMs);
            return res.TotalExtractedSeconds;
        }

        public static MkvSampleExtraction ExtractAudioSampleWithWindows(
            MkvFileInfo info,
            MkvAudioTrack track,
            string outputMkvPath,
            int maxWindows,
            int windowDurationMs)
        {
            List<long> startOffsets = SelectSampleOffsets(info, maxWindows, windowDurationMs);
            return ExtractAudioSampleByOffsets(info, track, outputMkvPath, startOffsets, windowDurationMs);
        }

        public static List<long> SelectStaggeredProbeOffsets(
            MkvFileInfo info,
            List<long> alreadyUsedOffsets,
            int maxAdditionalWindows,
            int windowDurationMs)
        {
            List<long> combined = new List<long>();
            HashSet<long> seen = new HashSet<long>();
            if (alreadyUsedOffsets != null)
            {
                foreach (long off in alreadyUsedOffsets)
                {
                    if (seen.Add(off))
                    {
                        combined.Add(off);
                    }
                }
            }

            if (info == null || info.CuePoints.Count < 4 || maxAdditionalWindows <= 0)
            {
                return combined;
            }

            double scaleToMs = info.TimecodeScaleNs / 1000000.0;
            if (scaleToMs <= 0) scaleToMs = 1.0;

            long firstTime = info.CuePoints[0].TimeTicks;
            long lastTime = info.CuePoints[info.CuePoints.Count - 1].TimeTicks;
            long totalMs = (long)((lastTime - firstTime) * scaleToMs);
            if (totalMs <= windowDurationMs * 4L)
            {
                return combined;
            }

            long marginMs = Math.Min(25000L, totalMs / 15L);
            long spanMs = Math.Max(1000L, totalMs - 2L * marginMs);
            int added = 0;

            // Sample midpoint slots staggered half a step off the primary grid.
            for (int i = 0; i < maxAdditionalWindows && added < maxAdditionalWindows; i++)
            {
                double frac = (i + 0.5) / maxAdditionalWindows;
                long targetMs = marginMs + (long)(frac * spanMs);
                long targetTicks = firstTime + (long)(targetMs / scaleToMs);
                MkvCuePoint best = FindCueAtOrBefore(info.CuePoints, targetTicks);
                if (best != null && seen.Add(best.FileOffset))
                {
                    combined.Add(best.FileOffset);
                    added++;
                }
            }

            combined.Sort();
            return combined;
        }

        public static MkvSampleExtraction ExtractAudioSampleByOffsets(
            MkvFileInfo info,
            MkvAudioTrack track,
            string outputMkvPath,
            List<long> startOffsets,
            int windowDurationMs)
        {
            if (info == null) throw new ArgumentNullException("info");
            if (track == null) throw new ArgumentNullException("track");

            double scaleToMs = info.TimecodeScaleNs / 1000000.0;
            if (scaleToMs <= 0)
            {
                scaleToMs = 1.0;
            }
            long windowTicks = (long)Math.Round(windowDurationMs / scaleToMs);
            long stepGapTicks = (long)Math.Round(32.0 / scaleToMs);

            List<long> offsets = new List<long>();
            if (startOffsets != null)
            {
                offsets.AddRange(startOffsets);
            }
            if (offsets.Count == 0 && info.FirstClusterOffset > 0)
            {
                offsets.Add(info.FirstClusterOffset);
            }

            string dir = Path.GetDirectoryName(outputMkvPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            MkvSampleExtraction extraction = new MkvSampleExtraction();
            extraction.SampleMkvPath = outputMkvPath;

            long totalExtractedTicks = 0;
            byte[] clustersBytes;

            using (FileStream fs = new FileStream(info.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536))
            using (MemoryStream clustersMs = new MemoryStream())
            {
                long cursorTicks = 0;

                foreach (long clusterStart in offsets)
                {
                    fs.Seek(clusterStart, SeekOrigin.Begin);
                    long winStartTick = -1;
                    long maxBlockTick = -1;

                    while (fs.Position < fs.Length)
                    {
                        byte[] idRaw;
                        byte[] szRaw;
                        long eid = EbmlReader.ReadElementId(fs, out idRaw);
                        if (eid != IdCluster)
                        {
                            break;
                        }
                        long csize = EbmlReader.ReadVintSize(fs, out szRaw);
                        if (csize <= 0 || csize > 128 * 1024 * 1024)
                        {
                            break;
                        }
                        long clusterEnd = Math.Min(fs.Length, fs.Position + csize);

                        using (MemoryStream clusterBody = new MemoryStream())
                        {
                            long clusterTick = 0;
                            bool wroteTimecode = false;
                            bool hasBlocks = false;

                            while (fs.Position < clusterEnd)
                            {
                                byte[] cidRaw;
                                byte[] bszRaw;
                                long cid = EbmlReader.ReadElementId(fs, out cidRaw);
                                if (cid < 0)
                                {
                                    break;
                                }
                                long bsize = EbmlReader.ReadVintSize(fs, out bszRaw);
                                if (bsize < 0 || fs.Position + bsize > clusterEnd)
                                {
                                    fs.Seek(clusterEnd, SeekOrigin.Begin);
                                    break;
                                }

                                if (cid == IdClusterTimecode && bsize > 0 && bsize <= 8)
                                {
                                    byte[] tcBuf = new byte[bsize];
                                    EbmlReader.ReadExact(fs, tcBuf, 0, (int)bsize);
                                    clusterTick = EbmlReader.ParseUnsignedInt(tcBuf, 0, (int)bsize);
                                    if (winStartTick < 0)
                                    {
                                        winStartTick = clusterTick;
                                    }
                                    if (maxBlockTick < clusterTick)
                                    {
                                        maxBlockTick = clusterTick;
                                    }
                                    long relTick = cursorTicks + Math.Max(0L, clusterTick - winStartTick);
                                    byte[] relBytes = EbmlReader.EncodeUnsignedInt(relTick);
                                    EbmlReader.WriteElement(clusterBody, new byte[] { 0xE7 }, relBytes, 0, relBytes.Length);
                                    wroteTimecode = true;
                                }
                                else if (cid == IdSimpleBlock && bsize >= 4)
                                {
                                    byte[] tnRaw;
                                    long tnum = EbmlReader.ReadVintSize(fs, out tnRaw);
                                    long remaining = bsize - tnRaw.Length;
                                    if (tnum == track.TrackNumber && remaining >= 2)
                                    {
                                        byte[] blockBuf = new byte[bsize];
                                        Buffer.BlockCopy(tnRaw, 0, blockBuf, 0, tnRaw.Length);
                                        EbmlReader.ReadExact(fs, blockBuf, tnRaw.Length, (int)remaining);
                                        short blockRel = unchecked((short)((blockBuf[tnRaw.Length] << 8) | blockBuf[tnRaw.Length + 1]));
                                        long absBlockTick = clusterTick + blockRel;
                                        if (absBlockTick > maxBlockTick)
                                        {
                                            maxBlockTick = absBlockTick;
                                        }
                                        EbmlReader.WriteElement(clusterBody, new byte[] { 0xA3 }, blockBuf, 0, blockBuf.Length);
                                        hasBlocks = true;
                                    }
                                    else if (remaining > 0)
                                    {
                                        fs.Seek(remaining, SeekOrigin.Current);
                                    }
                                }
                                else if (cid == IdBlockGroup && bsize >= 6)
                                {
                                    byte[] grpBuf = new byte[bsize];
                                    EbmlReader.ReadExact(fs, grpBuf, 0, (int)bsize);
                                    short blockRel;
                                    if (BlockGroupMatchesTrack(grpBuf, track.TrackNumber, out blockRel))
                                    {
                                        long absBlockTick = clusterTick + blockRel;
                                        if (absBlockTick > maxBlockTick)
                                        {
                                            maxBlockTick = absBlockTick;
                                        }
                                        EbmlReader.WriteElement(clusterBody, new byte[] { 0xA0 }, grpBuf, 0, grpBuf.Length);
                                        hasBlocks = true;
                                    }
                                }
                                else
                                {
                                    fs.Seek(bsize, SeekOrigin.Current);
                                }
                            }

                            if (wroteTimecode && hasBlocks)
                            {
                                byte[] bodyArr = clusterBody.ToArray();
                                EbmlReader.WriteElement(clustersMs, new byte[] { 0x1F, 0x43, 0xB6, 0x75 }, bodyArr, 0, bodyArr.Length);
                            }
                        }

                        if (winStartTick >= 0 && maxBlockTick - winStartTick >= windowTicks)
                        {
                            break;
                        }
                    }

                    if (winStartTick >= 0 && maxBlockTick >= winStartTick)
                    {
                        long span = (maxBlockTick - winStartTick) + stepGapTicks;
                        double tickToSec = scaleToMs / 1000.0;
                        SampleWindowInfo win = new SampleWindowInfo();
                        win.SampleStartSeconds = cursorTicks * tickToSec;
                        win.SampleEndSeconds = (cursorTicks + span) * tickToSec;
                        win.SourceStartSeconds = winStartTick * tickToSec;
                        win.SourceEndSeconds = maxBlockTick * tickToSec;
                        extraction.Windows.Add(win);
                        extraction.UsedClusterOffsets.Add(clusterStart);

                        cursorTicks += span;
                        totalExtractedTicks += span;
                    }
                }

                clustersBytes = clustersMs.ToArray();
            }

            // Assemble minimal valid Matroska container: EBML + Segment(Info + Tracks + Clusters)
            byte[] tracksElement;
            using (MemoryStream tms = new MemoryStream())
            {
                EbmlReader.WriteElement(tms, new byte[] { 0x16, 0x54, 0xAE, 0x6B }, track.RawTrackEntry, 0, track.RawTrackEntry.Length);
                tracksElement = tms.ToArray();
            }

            byte[] infoElem = info.RawInfoElement ?? BuildFallbackInfo(info.TimecodeScaleNs);
            long segPayloadLen = infoElem.Length + tracksElement.Length + clustersBytes.Length;
            byte[] segSizeBytes = EbmlReader.EncodeVintSize(segPayloadLen);

            using (FileStream outFs = new FileStream(outputMkvPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            {
                outFs.Write(info.RawEbmlHeader, 0, info.RawEbmlHeader.Length);
                outFs.Write(new byte[] { 0x18, 0x53, 0x80, 0x67 }, 0, 4);
                outFs.Write(segSizeBytes, 0, segSizeBytes.Length);
                outFs.Write(infoElem, 0, infoElem.Length);
                outFs.Write(tracksElement, 0, tracksElement.Length);
                outFs.Write(clustersBytes, 0, clustersBytes.Length);
            }

            extraction.TotalExtractedSeconds = totalExtractedTicks * (scaleToMs / 1000.0);
            return extraction;
        }

        private static List<long> SelectSampleOffsets(MkvFileInfo info, int maxWindows, int windowDurationMs)
        {
            List<long> offsets = new List<long>();
            if (info.CuePoints.Count == 0)
            {
                return offsets;
            }

            double scaleToMs = info.TimecodeScaleNs / 1000000.0;
            if (scaleToMs <= 0) scaleToMs = 1.0;

            long firstTime = info.CuePoints[0].TimeTicks;
            long lastTime = info.CuePoints[info.CuePoints.Count - 1].TimeTicks;
            long totalMs = (long)((lastTime - firstTime) * scaleToMs);

            if (totalMs <= windowDurationMs * 2L || info.CuePoints.Count <= maxWindows)
            {
                // Short clip: start from the beginning so we sample continuously.
                offsets.Add(info.CuePoints[0].FileOffset);
                return offsets;
            }

            long marginMs = Math.Min(30000L, totalMs / 12L);
            long spanMs = Math.Max(1000L, totalMs - 2L * marginMs);
            HashSet<long> seen = new HashSet<long>();

            for (int i = 0; i < maxWindows; i++)
            {
                double frac = maxWindows > 1 ? (double)i / (maxWindows - 1) : 0.0;
                long targetMs = marginMs + (long)(frac * spanMs);
                long targetTicks = firstTime + (long)(targetMs / scaleToMs);
                MkvCuePoint best = FindCueAtOrBefore(info.CuePoints, targetTicks);
                if (best != null && seen.Add(best.FileOffset))
                {
                    offsets.Add(best.FileOffset);
                }
            }
            return offsets;
        }

        private static MkvCuePoint FindCueAtOrBefore(List<MkvCuePoint> cues, long targetTicks)
        {
            int lo = 0;
            int hi = cues.Count - 1;
            int bestIdx = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (cues[mid].TimeTicks <= targetTicks)
                {
                    bestIdx = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return cues[bestIdx];
        }

        private static bool BlockGroupMatchesTrack(byte[] grpBuf, long targetTrackNum, out short blockRelTick)
        {
            blockRelTick = 0;
            int pos = 0;
            while (pos < grpBuf.Length)
            {
                long id = EbmlReader.ReadElementId(grpBuf, ref pos);
                long sz = EbmlReader.ReadVintSize(grpBuf, ref pos);
                if (sz < 0 || pos + sz > grpBuf.Length)
                {
                    break;
                }
                if (id == IdBlock && sz >= 4)
                {
                    int bpos = pos;
                    long tnum = EbmlReader.ReadVintSize(grpBuf, ref bpos);
                    if (bpos + 2 <= pos + sz)
                    {
                        blockRelTick = unchecked((short)((grpBuf[bpos] << 8) | grpBuf[bpos + 1]));
                    }
                    return tnum == targetTrackNum;
                }
                pos += (int)sz;
            }
            return false;
        }

        private static void ValidateDocType(byte[] ebmlBody)
        {
            int pos = 0;
            while (pos < ebmlBody.Length)
            {
                long id = EbmlReader.ReadElementId(ebmlBody, ref pos);
                long sz = EbmlReader.ReadVintSize(ebmlBody, ref pos);
                if (sz < 0 || pos + sz > ebmlBody.Length)
                {
                    break;
                }
                if (id == IdDocType)
                {
                    string docType = EbmlReader.ParseString(ebmlBody, pos, (int)sz, false);
                    if (docType != "matroska" && docType != "webm")
                    {
                        throw new InvalidDataException("Unsupported EBML DocType: " + docType);
                    }
                    return;
                }
                pos += (int)sz;
            }
        }

        private static void ParseSeekHead(byte[] body, long segStart, Dictionary<long, long> seekMap, List<long> nestedSeekHeads)
        {
            int pos = 0;
            while (pos < body.Length)
            {
                long id = EbmlReader.ReadElementId(body, ref pos);
                long sz = EbmlReader.ReadVintSize(body, ref pos);
                if (sz < 0 || pos + sz > body.Length) break;

                if (id == IdSeek)
                {
                    int sp = pos;
                    int send = pos + (int)sz;
                    long targetId = -1;
                    long relPos = -1;
                    while (sp < send)
                    {
                        long subId = EbmlReader.ReadElementId(body, ref sp);
                        long subSz = EbmlReader.ReadVintSize(body, ref sp);
                        if (subSz < 0 || sp + subSz > send) break;
                        if (subId == IdSeekId)
                        {
                            targetId = EbmlReader.ParseUnsignedInt(body, sp, (int)subSz);
                        }
                        else if (subId == IdSeekPosition)
                        {
                            relPos = EbmlReader.ParseUnsignedInt(body, sp, (int)subSz);
                        }
                        sp += (int)subSz;
                    }
                    if (targetId >= 0 && relPos >= 0)
                    {
                        long absPos = segStart + relPos;
                        if (!seekMap.ContainsKey(targetId))
                        {
                            seekMap[targetId] = absPos;
                        }
                        if (targetId == IdSeekHead && nestedSeekHeads != null && !nestedSeekHeads.Contains(absPos))
                        {
                            nestedSeekHeads.Add(absPos);
                        }
                    }
                }
                pos += (int)sz;
            }
        }

        private static void ReadSeekTarget(FileStream fs, long offset, long segStart, Dictionary<long, long> seekMap, List<long> nested)
        {
            byte[] body;
            if (ReadElementBytesAt(fs, offset, IdSeekHead, out body) != null)
            {
                ParseSeekHead(body, segStart, seekMap, nested);
            }
        }

        private static byte[] ReadElementBytesAt(FileStream fs, long offset, long expectedId, out byte[] bodyOut)
        {
            bodyOut = null;
            fs.Seek(offset, SeekOrigin.Begin);
            byte[] idRaw;
            byte[] szRaw;
            long eid = EbmlReader.ReadElementId(fs, out idRaw);
            if (eid != expectedId)
            {
                return null;
            }
            long sz = EbmlReader.ReadVintSize(fs, out szRaw);
            if (sz < 0 || sz > 32 * 1024 * 1024)
            {
                return null;
            }
            byte[] body = new byte[sz];
            EbmlReader.ReadExact(fs, body, 0, (int)sz);
            bodyOut = body;
            return WrapElement(idRaw, szRaw, body);
        }

        private static byte[] WrapElement(byte[] idRaw, byte[] szRaw, byte[] body)
        {
            byte[] result = new byte[idRaw.Length + szRaw.Length + body.Length];
            Buffer.BlockCopy(idRaw, 0, result, 0, idRaw.Length);
            Buffer.BlockCopy(szRaw, 0, result, idRaw.Length, szRaw.Length);
            Buffer.BlockCopy(body, 0, result, idRaw.Length + szRaw.Length, body.Length);
            return result;
        }

        private static void ParseInfo(byte[] body, MkvFileInfo info)
        {
            double rawDuration = 0.0;
            int pos = 0;
            while (pos < body.Length)
            {
                long id = EbmlReader.ReadElementId(body, ref pos);
                long sz = EbmlReader.ReadVintSize(body, ref pos);
                if (sz < 0 || pos + sz > body.Length) break;

                if (id == IdTimecodeScale)
                {
                    long ts = EbmlReader.ParseUnsignedInt(body, pos, (int)sz);
                    if (ts > 0) info.TimecodeScaleNs = ts;
                }
                else if (id == IdDuration)
                {
                    rawDuration = EbmlReader.ParseFloat(body, pos, (int)sz);
                }
                pos += (int)sz;
            }
            if (rawDuration > 0)
            {
                info.DurationSeconds = rawDuration * (info.TimecodeScaleNs / 1000000000.0);
            }
        }

        private static void ParseTracks(byte[] body, MkvFileInfo info)
        {
            int pos = 0;
            int audioIdx = 0;
            while (pos < body.Length)
            {
                int entryStart = pos;
                long id = EbmlReader.ReadElementId(body, ref pos);
                long sz = EbmlReader.ReadVintSize(body, ref pos);
                if (sz < 0 || pos + sz > body.Length) break;

                if (id == IdTrackEntry)
                {
                    int entryEnd = pos + (int)sz;
                    MkvAudioTrack trk = ParseSingleTrackEntry(body, pos, entryEnd);
                    if (trk != null)
                    {
                        trk.AudioIndex = audioIdx++;
                        byte[] rawEntry = new byte[entryEnd - entryStart];
                        Buffer.BlockCopy(body, entryStart, rawEntry, 0, rawEntry.Length);
                        trk.RawTrackEntry = rawEntry;
                        info.AudioTracks.Add(trk);
                    }
                }
                pos += (int)sz;
            }
        }

        private static MkvAudioTrack ParseSingleTrackEntry(byte[] buf, int start, int end)
        {
            long trackNumber = 0;
            ulong trackUid = 0;
            long trackType = 0;
            bool isDefault = true; // Matroska spec default is 1
            bool isForced = false;
            string codecId = string.Empty;
            string name = string.Empty;
            string lang = "und";
            string langIetf = string.Empty;
            double sampleRate = 8000.0;
            int channels = 1;
            int bitDepth = 0;

            int pos = start;
            while (pos < end)
            {
                long id = EbmlReader.ReadElementId(buf, ref pos);
                long sz = EbmlReader.ReadVintSize(buf, ref pos);
                if (sz < 0 || pos + sz > end) break;

                if (id == IdTrackNumber) trackNumber = EbmlReader.ParseUnsignedInt(buf, pos, (int)sz);
                else if (id == IdTrackUid) trackUid = (ulong)EbmlReader.ParseUnsignedInt(buf, pos, (int)sz);
                else if (id == IdTrackType) trackType = EbmlReader.ParseUnsignedInt(buf, pos, (int)sz);
                else if (id == IdFlagDefault) isDefault = EbmlReader.ParseUnsignedInt(buf, pos, (int)sz) != 0;
                else if (id == IdFlagForced) isForced = EbmlReader.ParseUnsignedInt(buf, pos, (int)sz) != 0;
                else if (id == IdCodecId) codecId = EbmlReader.ParseString(buf, pos, (int)sz, false);
                else if (id == IdName) name = EbmlReader.ParseString(buf, pos, (int)sz, true);
                else if (id == IdLanguage) lang = EbmlReader.ParseString(buf, pos, (int)sz, false);
                else if (id == IdLanguageIetf) langIetf = EbmlReader.ParseString(buf, pos, (int)sz, true);
                else if (id == IdAudio)
                {
                    int ap = pos;
                    int aend = pos + (int)sz;
                    while (ap < aend)
                    {
                        long aid = EbmlReader.ReadElementId(buf, ref ap);
                        long asz = EbmlReader.ReadVintSize(buf, ref ap);
                        if (asz < 0 || ap + asz > aend) break;
                        if (aid == IdSamplingFrequency) sampleRate = EbmlReader.ParseFloat(buf, ap, (int)asz);
                        else if (aid == IdChannels) channels = (int)EbmlReader.ParseUnsignedInt(buf, ap, (int)asz);
                        else if (aid == IdBitDepth) bitDepth = (int)EbmlReader.ParseUnsignedInt(buf, ap, (int)asz);
                        ap += (int)asz;
                    }
                }
                pos += (int)sz;
            }

            if (trackType != 2)
            {
                return null;
            }

            MkvAudioTrack trk = new MkvAudioTrack();
            trk.TrackNumber = trackNumber;
            trk.TrackUid = trackUid;
            trk.CodecId = codecId;
            trk.Name = name;
            trk.Language = string.IsNullOrEmpty(lang) ? "und" : lang;
            trk.LanguageIetf = langIetf;
            trk.SampleRate = sampleRate;
            trk.Channels = channels;
            trk.BitDepth = bitDepth;
            trk.IsDefault = isDefault;
            trk.IsForced = isForced;
            return trk;
        }

        private static void ParseCues(byte[] body, long segStart, List<MkvCuePoint> cues)
        {
            int pos = 0;
            while (pos < body.Length)
            {
                long id = EbmlReader.ReadElementId(body, ref pos);
                long sz = EbmlReader.ReadVintSize(body, ref pos);
                if (sz < 0 || pos + sz > body.Length) break;

                if (id == IdCuePoint)
                {
                    int cp = pos;
                    int cend = pos + (int)sz;
                    long timeTicks = -1;
                    long clusterRelPos = -1;
                    while (cp < cend)
                    {
                        long cid = EbmlReader.ReadElementId(body, ref cp);
                        long csz = EbmlReader.ReadVintSize(body, ref cp);
                        if (csz < 0 || cp + csz > cend) break;
                        if (cid == IdCueTime)
                        {
                            timeTicks = EbmlReader.ParseUnsignedInt(body, cp, (int)csz);
                        }
                        else if (cid == IdCueTrackPositions && clusterRelPos < 0)
                        {
                            int tp = cp;
                            int tend = cp + (int)csz;
                            while (tp < tend)
                            {
                                long tid = EbmlReader.ReadElementId(body, ref tp);
                                long tsz = EbmlReader.ReadVintSize(body, ref tp);
                                if (tsz < 0 || tp + tsz > tend) break;
                                if (tid == IdCueClusterPosition)
                                {
                                    clusterRelPos = EbmlReader.ParseUnsignedInt(body, tp, (int)tsz);
                                }
                                tp += (int)tsz;
                            }
                        }
                        cp += (int)csz;
                    }
                    if (timeTicks >= 0 && clusterRelPos >= 0)
                    {
                        MkvCuePoint pt = new MkvCuePoint();
                        pt.TimeTicks = timeTicks;
                        pt.FileOffset = segStart + clusterRelPos;
                        cues.Add(pt);
                    }
                }
                pos += (int)sz;
            }
            cues.Sort(delegate(MkvCuePoint a, MkvCuePoint b) { return a.TimeTicks.CompareTo(b.TimeTicks); });
        }

        private static void ScanClusterHeaders(FileStream fs, long firstClusterPos, List<MkvCuePoint> cues)
        {
            fs.Seek(firstClusterPos, SeekOrigin.Begin);
            while (fs.Position < fs.Length)
            {
                long cpos = fs.Position;
                byte[] idRaw;
                byte[] szRaw;
                long eid = EbmlReader.ReadElementId(fs, out idRaw);
                if (eid != IdCluster)
                {
                    if (eid < 0) break;
                    long skip = EbmlReader.ReadVintSize(fs, out szRaw);
                    if (skip <= 0) break;
                    fs.Seek(skip, SeekOrigin.Current);
                    continue;
                }
                long csize = EbmlReader.ReadVintSize(fs, out szRaw);
                if (csize <= 0) break;
                long cend = Math.Min(fs.Length, fs.Position + csize);

                byte[] subIdRaw;
                byte[] subSzRaw;
                long subId = EbmlReader.ReadElementId(fs, out subIdRaw);
                long subSz = EbmlReader.ReadVintSize(fs, out subSzRaw);
                if (subId == IdClusterTimecode && subSz > 0 && subSz <= 8)
                {
                    byte[] tcBuf = new byte[subSz];
                    EbmlReader.ReadExact(fs, tcBuf, 0, (int)subSz);
                    MkvCuePoint pt = new MkvCuePoint();
                    pt.TimeTicks = EbmlReader.ParseUnsignedInt(tcBuf, 0, (int)subSz);
                    pt.FileOffset = cpos;
                    cues.Add(pt);
                }
                fs.Seek(cend, SeekOrigin.Begin);
            }
        }

        private static byte[] BuildFallbackInfo(long timecodeScaleNs)
        {
            byte[] tsBytes = EbmlReader.EncodeUnsignedInt(timecodeScaleNs);
            using (MemoryStream ms = new MemoryStream())
            {
                using (MemoryStream inner = new MemoryStream())
                {
                    EbmlReader.WriteElement(inner, new byte[] { 0x2A, 0xD7, 0xB1 }, tsBytes, 0, tsBytes.Length);
                    byte[] innerArr = inner.ToArray();
                    EbmlReader.WriteElement(ms, new byte[] { 0x15, 0x49, 0xA9, 0x66 }, innerArr, 0, innerArr.Length);
                }
                return ms.ToArray();
            }
        }
    }
}
