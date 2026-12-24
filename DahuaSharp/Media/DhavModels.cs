using System;
using System.Buffers.Binary;
using DahuaSharp.Protocol;

namespace DahuaSharp.Media
{
    public enum DhavFrameType : byte
    {
        Audio = 0xf0,
        Info = 0xf1,
        Snapshot = 0xfb,
        VideoPFrame = 0xfc,
        VideoIFrame = 0xfd,
        VideoBFrame = 0xfe
    }

    public enum DhavVideoCodec
    {
        Unknown = 0,
        Mpeg4 = 1,
        H264 = 2,
        Mjpeg = 3,
        Mpeg2 = 4,
        H265 = 5
    }

    public enum DhavAudioCodec
    {
        Unknown = 0,
        Pcm = 1,
        G711A = 2,
        G711U = 3,
        Aac = 4,
        Adpcm = 5
    }

    /// <summary>
    /// Parsed media frame from a Dahua DHAV container stream (live view, playback, or .dav file).
    /// </summary>
    public sealed class DhavFrame
    {
        public const int BaseHeaderSize = 24;
        public const int TrailerSize = 8;
        public const int MinFrameSize = BaseHeaderSize + TrailerSize;

        public DhavFrameType FrameType { get; init; }
        public byte SubType { get; init; }
        public byte Channel { get; init; }
        public byte SubFrameIndex { get; init; }
        public uint Sequence { get; init; }
        public int TotalLength { get; init; }
        public uint RawTimestamp { get; init; }
        public DateTime? Timestamp { get; init; }
        public ushort TimestampMs { get; init; }
        public byte HeaderChecksum { get; init; }
        public bool ChecksumValid { get; init; }

        // Video metadata parsed from extended headers (0x80 / 0x81 / 0x82)
        public int? Width { get; init; }
        public int? Height { get; init; }
        public int? FrameRate { get; init; }
        public DhavVideoCodec VideoCodec { get; init; }

        // Audio metadata parsed from extended header (0x83)
        public DhavAudioCodec AudioCodec { get; init; }
        public int? AudioChannels { get; init; }
        public int? AudioSampleRate { get; init; }

        public byte[] ExtendedHeader { get; init; } = Array.Empty<byte>();
        public byte[] Payload { get; init; } = Array.Empty<byte>();
        public byte[] RawFrame { get; init; } = Array.Empty<byte>();

        public bool IsVideo =>
            FrameType == DhavFrameType.VideoIFrame ||
            FrameType == DhavFrameType.VideoPFrame ||
            FrameType == DhavFrameType.VideoBFrame;

        public bool IsKeyFrame => FrameType == DhavFrameType.VideoIFrame;

        public bool IsAudio => FrameType == DhavFrameType.Audio;

        /// <summary>
        /// Builds a valid DHAV binary frame (24-byte header + extended header + payload + 8-byte "dhav" trailer).
        /// </summary>
        public static byte[] BuildFrameBytes(
            DhavFrameType frameType,
            byte channel,
            uint sequence,
            DateTime timestamp,
            ushort timestampMs,
            ReadOnlySpan<byte> payload,
            ReadOnlySpan<byte> extendedHeader = default,
            byte subType = 0)
        {
            if (extendedHeader.Length > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(extendedHeader), "DHAV extended header cannot exceed 255 bytes.");
            }

            int totalLength = BaseHeaderSize + extendedHeader.Length + payload.Length + TrailerSize;
            var buffer = new byte[totalLength];

            // Header magic "DHAV"
            buffer[0] = (byte)'D';
            buffer[1] = (byte)'H';
            buffer[2] = (byte)'A';
            buffer[3] = (byte)'V';
            buffer[4] = (byte)frameType;
            buffer[5] = subType;
            buffer[6] = channel;
            buffer[7] = 0x00;
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), sequence);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), (uint)totalLength);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), DahuaTimeCodec.Encode(timestamp));
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(20, 2), timestampMs);
            buffer[22] = (byte)extendedHeader.Length;
            buffer[23] = ComputeHeaderChecksum(buffer.AsSpan(0, 23));

            int pos = BaseHeaderSize;
            if (!extendedHeader.IsEmpty)
            {
                extendedHeader.CopyTo(buffer.AsSpan(pos, extendedHeader.Length));
                pos += extendedHeader.Length;
            }

            if (!payload.IsEmpty)
            {
                payload.CopyTo(buffer.AsSpan(pos, payload.Length));
                pos += payload.Length;
            }

            // Trailer magic "dhav" + totalLength (UInt32 LE)
            buffer[pos] = (byte)'d';
            buffer[pos + 1] = (byte)'h';
            buffer[pos + 2] = (byte)'a';
            buffer[pos + 3] = (byte)'v';
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(pos + 4, 4), (uint)totalLength);

            return buffer;
        }

        public static byte ComputeHeaderChecksum(ReadOnlySpan<byte> first23Bytes)
        {
            if (first23Bytes.Length < 23) throw new ArgumentOutOfRangeException(nameof(first23Bytes));
            int sum = 0;
            for (int i = 0; i < 23; i++)
            {
                sum += first23Bytes[i];
            }
            return (byte)(sum & 0xFF);
        }
    }
}
