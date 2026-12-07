using System;
using System.IO;

namespace MPVDialogueImprovement.Mkv
{
    /// <summary>Receives one Matroska block of the scanned track. Return false to stop scanning.</summary>
    public delegate bool MkvBlockHandler(double timeSeconds, byte[] block, int payloadOffset, int payloadLength);

    /// <summary>
    /// Sequentially walks every Cluster of a Matroska file and hands the blocks of one track to a callback,
    /// seeking past all other payloads (video is never read). Small read buffer keeps network-share I/O low.
    /// </summary>
    public static class MkvBlockScanner
    {
        private const long IdSegment = 0x18538067L;
        private const long IdCluster = 0x1F43B675L;
        private const long IdTimecode = 0xE7L;
        private const long IdSimpleBlock = 0xA3L;
        private const long IdBlockGroup = 0xA0L;
        private const long IdBlock = 0xA1L;
        private const long IdInfo = 0x1549A966L;
        private const long IdTimecodeScale = 0x2AD7B1L;

        public static void Scan(string path, long trackNumber, MkvBlockHandler handler, Action<double> progress)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 16 * 1024))
            {
                long fileLen = fs.Length;
                byte[] raw;
                long id = EbmlReader.ReadElementId(fs, out raw);
                long size = EbmlReader.ReadVintSize(fs, out raw);
                if (id != 0x1A45DFA3L || size < 0) throw new InvalidDataException("Not a Matroska file.");
                fs.Seek(size, SeekOrigin.Current);

                id = EbmlReader.ReadElementId(fs, out raw);
                size = EbmlReader.ReadVintSize(fs, out raw);
                if (id != IdSegment) throw new InvalidDataException("Matroska Segment not found.");
                long segEnd = IsUnknownSize(raw, size) ? fileLen : Math.Min(fileLen, fs.Position + size);

                long scaleNs = 1000000L;
                long lastProgressPos = 0;
                byte[] blockBuf = new byte[64 * 1024];

                while (fs.Position < segEnd)
                {
                    long elemStart = fs.Position;
                    id = EbmlReader.ReadElementId(fs, out raw);
                    if (id < 0) break;
                    size = EbmlReader.ReadVintSize(fs, out raw);
                    if (size < 0) break;
                    bool unknown = IsUnknownSize(raw, size);
                    long end = unknown ? segEnd : Math.Min(segEnd, fs.Position + size);

                    if (id == IdInfo && !unknown)
                    {
                        scaleNs = ReadTimecodeScale(fs, end, scaleNs);
                        fs.Seek(end, SeekOrigin.Begin);
                        continue;
                    }
                    if (id != IdCluster)
                    {
                        if (unknown) break;
                        fs.Seek(end, SeekOrigin.Begin);
                        continue;
                    }

                    if (!ParseClusterBody(fs, end, unknown, fileLen, trackNumber, scaleNs, ref blockBuf, handler)) return;
                    if (!unknown) fs.Seek(end, SeekOrigin.Begin);

                    if (progress != null && fs.Position - lastProgressPos > 64L * 1024 * 1024)
                    {
                        lastProgressPos = fs.Position;
                        progress((double)fs.Position / Math.Max(1, fileLen));
                    }
                    if (elemStart == fs.Position) break;
                }
                if (progress != null) progress(1.0);
            }
        }

        /// <summary>
        /// Scans the Clusters that start in [startOffset, endOffset) (absolute file positions of Cluster elements,
        /// e.g. from Cues). Independent ranges can be scanned concurrently on separate handles.
        /// </summary>
        public static void ScanClusterRange(string path, long trackNumber, long scaleNs, long startOffset, long endOffset, MkvBlockHandler handler)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 16 * 1024))
            {
                long fileLen = fs.Length;
                byte[] raw;
                byte[] blockBuf = new byte[64 * 1024];
                fs.Seek(startOffset, SeekOrigin.Begin);
                while (fs.Position < endOffset && fs.Position < fileLen)
                {
                    long elemStart = fs.Position;
                    long id = EbmlReader.ReadElementId(fs, out raw);
                    if (id < 0) break;
                    long size = EbmlReader.ReadVintSize(fs, out raw);
                    if (size < 0) break;
                    bool unknown = IsUnknownSize(raw, size);
                    long end = unknown ? fileLen : Math.Min(fileLen, fs.Position + size);
                    if (id != IdCluster)
                    {
                        if (unknown) break;
                        fs.Seek(end, SeekOrigin.Begin);
                        continue;
                    }
                    if (!ParseClusterBody(fs, end, unknown, fileLen, trackNumber, scaleNs, ref blockBuf, handler)) return;
                    if (!unknown) fs.Seek(end, SeekOrigin.Begin);
                    if (elemStart == fs.Position) break;
                }
            }
        }

        private static bool ParseClusterBody(FileStream fs, long end, bool unknown, long fileLen, long trackNumber, long scaleNs,
            ref byte[] blockBuf, MkvBlockHandler handler)
        {
            byte[] raw;
            long clusterTime = 0;
            while (fs.Position < end)
            {
                long childStart = fs.Position;
                long cid = EbmlReader.ReadElementId(fs, out raw);
                if (cid < 0) break;
                if (unknown && (cid == IdCluster || cid == 0x1C53BB6BL || cid == 0x1254C367L || cid == 0x1941A469L))
                {
                    fs.Seek(childStart, SeekOrigin.Begin);
                    break;
                }
                long csize = EbmlReader.ReadVintSize(fs, out raw);
                if (csize < 0 || fs.Position + csize > fileLen) { fs.Seek(end, SeekOrigin.Begin); break; }
                long childEnd = fs.Position + csize;

                if (cid == IdTimecode && csize <= 8)
                {
                    byte[] tc = new byte[csize];
                    EbmlReader.ReadExact(fs, tc, 0, (int)csize);
                    clusterTime = EbmlReader.ParseUnsignedInt(tc, 0, (int)csize);
                }
                else if (cid == IdSimpleBlock && csize >= 4)
                {
                    if (!HandleBlock(fs, csize, trackNumber, clusterTime, scaleNs, ref blockBuf, handler)) return false;
                }
                else if (cid == IdBlockGroup)
                {
                    while (fs.Position < childEnd)
                    {
                        long gid = EbmlReader.ReadElementId(fs, out raw);
                        long gsz = EbmlReader.ReadVintSize(fs, out raw);
                        if (gid < 0 || gsz < 0 || fs.Position + gsz > childEnd) break;
                        if (gid == IdBlock && gsz >= 4)
                        {
                            if (!HandleBlock(fs, gsz, trackNumber, clusterTime, scaleNs, ref blockBuf, handler)) return false;
                        }
                        else
                        {
                            fs.Seek(gsz, SeekOrigin.Current);
                        }
                    }
                }
                fs.Seek(childEnd, SeekOrigin.Begin);
            }
            return true;
        }

        private static bool HandleBlock(FileStream fs, long size, long trackNumber, long clusterTime, long scaleNs,
            ref byte[] blockBuf, MkvBlockHandler handler)
        {
            long start = fs.Position;
            byte[] tnRaw;
            long tn = EbmlReader.ReadVintSize(fs, out tnRaw);
            if (tn != trackNumber)
            {
                fs.Seek(start + size, SeekOrigin.Begin);
                return true;
            }
            int rest = (int)(size - tnRaw.Length);
            if (rest < 3)
            {
                fs.Seek(start + size, SeekOrigin.Begin);
                return true;
            }
            if (blockBuf.Length < rest) blockBuf = new byte[rest * 2];
            EbmlReader.ReadExact(fs, blockBuf, 0, rest);
            short rel = unchecked((short)((blockBuf[0] << 8) | blockBuf[1]));
            double t = (clusterTime + rel) * (scaleNs / 1e9);
            return handler(t, blockBuf, 3, rest - 3);
        }

        private static long ReadTimecodeScale(FileStream fs, long end, long fallback)
        {
            byte[] raw;
            while (fs.Position < end)
            {
                long id = EbmlReader.ReadElementId(fs, out raw);
                long sz = EbmlReader.ReadVintSize(fs, out raw);
                if (id < 0 || sz < 0 || fs.Position + sz > end) break;
                if (id == IdTimecodeScale && sz <= 8)
                {
                    byte[] b = new byte[sz];
                    EbmlReader.ReadExact(fs, b, 0, (int)sz);
                    long v = EbmlReader.ParseUnsignedInt(b, 0, (int)sz);
                    return v > 0 ? v : fallback;
                }
                fs.Seek(sz, SeekOrigin.Current);
            }
            return fallback;
        }

        private static bool IsUnknownSize(byte[] raw, long value)
        {
            if (raw == null || raw.Length == 0) return false;
            long allOnes = (1L << (7 * raw.Length)) - 1;
            return value == allOnes;
        }
    }
}
