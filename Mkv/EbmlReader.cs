using System;
using System.IO;
using System.Text;

namespace MPVDialogueImprovement.Mkv
{
    /// <summary>
    /// Low-level EBML VINT and primitive readers/writers for Matroska parsing.
    /// </summary>
    public static class EbmlReader
    {
        public static long ReadElementId(Stream stream, out byte[] rawBytes)
        {
            int first = stream.ReadByte();
            if (first < 0)
            {
                rawBytes = new byte[0];
                return -1;
            }
            int len = GetVintLength((byte)first);
            if (len <= 0 || len > 4)
            {
                throw new InvalidDataException("Invalid EBML element ID marker byte: 0x" + first.ToString("X2"));
            }
            rawBytes = new byte[len];
            rawBytes[0] = (byte)first;
            if (len > 1)
            {
                ReadExact(stream, rawBytes, 1, len - 1);
            }
            long val = 0;
            for (int i = 0; i < len; i++)
            {
                val = (val << 8) | rawBytes[i];
            }
            return val;
        }

        public static long ReadVintSize(Stream stream, out byte[] rawBytes)
        {
            int first = stream.ReadByte();
            if (first < 0)
            {
                rawBytes = new byte[0];
                return -1;
            }
            int len = GetVintLength((byte)first);
            if (len <= 0 || len > 8)
            {
                throw new InvalidDataException("Invalid EBML size marker byte: 0x" + first.ToString("X2"));
            }
            rawBytes = new byte[len];
            rawBytes[0] = (byte)first;
            if (len > 1)
            {
                ReadExact(stream, rawBytes, 1, len - 1);
            }
            return DecodeVintData(rawBytes, 0, len);
        }

        public static long ReadElementId(byte[] buffer, ref int offset)
        {
            if (offset >= buffer.Length)
            {
                return -1;
            }
            byte first = buffer[offset];
            int len = GetVintLength(first);
            if (len <= 0 || len > 4 || offset + len > buffer.Length)
            {
                throw new InvalidDataException("Invalid EBML element ID in buffer.");
            }
            long val = 0;
            for (int i = 0; i < len; i++)
            {
                val = (val << 8) | buffer[offset + i];
            }
            offset += len;
            return val;
        }

        public static long ReadVintSize(byte[] buffer, ref int offset)
        {
            if (offset >= buffer.Length)
            {
                return -1;
            }
            byte first = buffer[offset];
            int len = GetVintLength(first);
            if (len <= 0 || len > 8 || offset + len > buffer.Length)
            {
                throw new InvalidDataException("Invalid EBML size in buffer.");
            }
            long val = DecodeVintData(buffer, offset, len);
            offset += len;
            return val;
        }

        public static int GetVintLength(byte firstByte)
        {
            for (int n = 1; n <= 8; n++)
            {
                if ((firstByte & (1 << (8 - n))) != 0)
                {
                    return n;
                }
            }
            return 0;
        }

        private static long DecodeVintData(byte[] buf, int offset, int len)
        {
            byte mask = (byte)((1 << (8 - len)) - 1);
            long val = buf[offset] & mask;
            for (int i = 1; i < len; i++)
            {
                val = (val << 8) | buf[offset + i];
            }
            long unknownMarker = (1L << (7 * len)) - 1L;
            if (val == unknownMarker)
            {
                return -1;
            }
            return val;
        }

        public static byte[] EncodeVintSize(long value)
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException("value");
            }
            for (int n = 1; n <= 8; n++)
            {
                long limit = (1L << (7 * n)) - 2L;
                if (value <= limit)
                {
                    byte[] bytes = new byte[n];
                    long tmp = value;
                    for (int i = n - 1; i >= 0; i--)
                    {
                        bytes[i] = (byte)(tmp & 0xFF);
                        tmp >>= 8;
                    }
                    bytes[0] |= (byte)(1 << (8 - n));
                    return bytes;
                }
            }
            throw new ArgumentOutOfRangeException("value");
        }

        public static byte[] EncodeUnsignedInt(long value)
        {
            if (value <= 0)
            {
                return new byte[] { 0 };
            }
            int len = 0;
            long tmp = value;
            while (tmp > 0)
            {
                len++;
                tmp >>= 8;
            }
            byte[] bytes = new byte[len];
            tmp = value;
            for (int i = len - 1; i >= 0; i--)
            {
                bytes[i] = (byte)(tmp & 0xFF);
                tmp >>= 8;
            }
            return bytes;
        }

        public static long ParseUnsignedInt(byte[] buffer, int offset, int length)
        {
            long val = 0;
            for (int i = 0; i < length; i++)
            {
                val = (val << 8) | buffer[offset + i];
            }
            return val;
        }

        public static double ParseFloat(byte[] buffer, int offset, int length)
        {
            if (length == 4)
            {
                byte[] le = new byte[4];
                for (int i = 0; i < 4; i++)
                {
                    le[i] = buffer[offset + 3 - i];
                }
                return BitConverter.ToSingle(le, 0);
            }
            if (length == 8)
            {
                byte[] le = new byte[8];
                for (int i = 0; i < 8; i++)
                {
                    le[i] = buffer[offset + 7 - i];
                }
                return BitConverter.ToDouble(le, 0);
            }
            return 0.0;
        }

        public static string ParseString(byte[] buffer, int offset, int length, bool utf8)
        {
            if (length <= 0)
            {
                return string.Empty;
            }
            int actualLen = length;
            while (actualLen > 0 && buffer[offset + actualLen - 1] == 0)
            {
                actualLen--;
            }
            Encoding enc = utf8 ? Encoding.UTF8 : Encoding.ASCII;
            return enc.GetString(buffer, offset, actualLen);
        }

        public static void WriteElement(Stream dest, byte[] idBytes, byte[] payload, int payloadOffset, int payloadLength)
        {
            dest.Write(idBytes, 0, idBytes.Length);
            byte[] sizeBytes = EncodeVintSize(payloadLength);
            dest.Write(sizeBytes, 0, sizeBytes.Length);
            if (payloadLength > 0)
            {
                dest.Write(payload, payloadOffset, payloadLength);
            }
        }

        public static void ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, offset + total, count - total);
                if (n <= 0)
                {
                    throw new EndOfStreamException("Unexpected end of MKV stream.");
                }
                total += n;
            }
        }
    }
}
