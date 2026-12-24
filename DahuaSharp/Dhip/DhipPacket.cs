using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Protocol;

namespace DahuaSharp.Dhip
{
    /// <summary>
    /// Binary framing for the modern Dahua DHIP (JSON-RPC over TCP port 37777) protocol.
    /// 32-byte header layout (little-endian):
    ///   [0..3]   Header length (0x00000020 = 32)
    ///   [4..7]   Magic ASCII "DHIP" (0x44, 0x48, 0x49, 0x50)
    ///   [8..11]  SessionId (UInt32)
    ///   [12..15] RequestId (UInt32)
    ///   [16..19] TotalPayloadLength = JsonLength + BinaryLength (UInt32)
    ///   [20..23] Reserved / 0 (UInt32)
    ///   [24..27] JsonLength (UInt32)
    ///   [28..31] Reserved / BinaryFlags (UInt32)
    ///   [32..]   UTF-8 JSON payload + optional BinaryPayload
    /// </summary>
    public sealed class DhipPacket
    {
        public const int HeaderSize = 32;
        public const int DefaultMaxPayloadLength = 16 * 1024 * 1024; // 16 MiB
        private static readonly byte[] MagicBytes = { (byte)'D', (byte)'H', (byte)'I', (byte)'P' };

        public uint SessionId { get; }
        public uint RequestId { get; }
        public string JsonPayload { get; }
        public byte[] BinaryPayload { get; }

        public DhipPacket(uint sessionId, uint requestId, string jsonPayload, byte[] binaryPayload = null)
        {
            SessionId = sessionId;
            RequestId = requestId;
            JsonPayload = jsonPayload ?? throw new ArgumentNullException(nameof(jsonPayload));
            BinaryPayload = binaryPayload ?? Array.Empty<byte>();
        }

        public byte[] ToBytes()
        {
            byte[] jsonBytes = Encoding.UTF8.GetBytes(JsonPayload);
            int totalPayloadLength = jsonBytes.Length + BinaryPayload.Length;

            var buffer = new byte[HeaderSize + totalPayloadLength];
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), HeaderSize);
            MagicBytes.CopyTo(buffer.AsSpan(4, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), SessionId);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), RequestId);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), (uint)totalPayloadLength);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(20, 4), 0u);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(24, 4), (uint)jsonBytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(28, 4), 0u);

            if (jsonBytes.Length > 0)
            {
                Buffer.BlockCopy(jsonBytes, 0, buffer, HeaderSize, jsonBytes.Length);
            }

            if (BinaryPayload.Length > 0)
            {
                Buffer.BlockCopy(BinaryPayload, 0, buffer, HeaderSize + jsonBytes.Length, BinaryPayload.Length);
            }

            return buffer;
        }

        public async Task WriteToAsync(Stream stream, CancellationToken cancellationToken = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            byte[] bytes = ToBytes();
            await stream.WriteAsync(bytes.AsMemory(), cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public static async Task<DhipPacket> ReadFromAsync(
            Stream stream,
            int maxPayloadLength = DefaultMaxPayloadLength,
            CancellationToken cancellationToken = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (maxPayloadLength < 0) throw new ArgumentOutOfRangeException(nameof(maxPayloadLength));

            var header = new byte[HeaderSize];
            await stream.ReadExactAsync(header.AsMemory(), cancellationToken).ConfigureAwait(false);

            uint headerLen = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
            if (headerLen != HeaderSize || !header.AsSpan(4, 4).SequenceEqual(MagicBytes))
            {
                throw new ProtocolException(
                    $"Invalid DHIP header: length={headerLen}, magic='{Encoding.ASCII.GetString(header, 4, 4)}'.");
            }

            uint sessionId = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
            uint requestId = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
            uint totalLength = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16, 4));
            uint jsonLength = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(24, 4));

            if (totalLength > (uint)maxPayloadLength)
            {
                throw new ProtocolException(
                    $"DHIP packet declares payload length {totalLength} bytes, exceeding maximum allowed {maxPayloadLength} bytes.");
            }

            if (jsonLength == 0 || jsonLength > totalLength)
            {
                jsonLength = totalLength;
            }

            byte[] payload = totalLength > 0 ? new byte[totalLength] : Array.Empty<byte>();
            if (totalLength > 0)
            {
                await stream.ReadExactAsync(payload.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            string json = jsonLength > 0
                ? Encoding.UTF8.GetString(payload, 0, (int)jsonLength).TrimEnd('\0')
                : string.Empty;

            int binaryLength = (int)(totalLength - jsonLength);
            byte[] binaryData = Array.Empty<byte>();
            if (binaryLength > 0)
            {
                binaryData = new byte[binaryLength];
                Buffer.BlockCopy(payload, (int)jsonLength, binaryData, 0, binaryLength);
            }

            return new DhipPacket(sessionId, requestId, json, binaryData);
        }

        /// <summary>
        /// Wraps this JSON-RPC payload in a DVR-IP 0xf6 frame (as captured in Docs/Conversation).
        /// </summary>
        public DvripFrame ToDvripF6Frame()
        {
            byte[] jsonBytes = Encoding.UTF8.GetBytes(JsonPayload);
            var extra = new byte[jsonBytes.Length + BinaryPayload.Length];
            Buffer.BlockCopy(jsonBytes, 0, extra, 0, jsonBytes.Length);
            if (BinaryPayload.Length > 0)
            {
                Buffer.BlockCopy(BinaryPayload, 0, extra, jsonBytes.Length, BinaryPayload.Length);
            }

            var frame = new DvripFrame(DvripCommand.JsonRpc, extra);
            frame.SetHeaderUInt32(8, RequestId);
            frame.SetHeaderInt32(16, jsonBytes.Length);
            frame.SetHeaderUInt32(24, SessionId);
            return frame;
        }

        /// <summary>
        /// Extracts a DhipPacket from a DVR-IP 0xf6 frame.
        /// </summary>
        public static DhipPacket FromDvripF6Frame(DvripFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Command != DvripCommand.JsonRpc)
            {
                throw new ProtocolException($"Expected DVR-IP JsonRpc frame (0xf6), got 0x{frame.RawCommand:x2}.");
            }

            uint requestId = frame.GetHeaderUInt32(8);
            int jsonLength = frame.GetHeaderInt32(16);
            uint sessionId = frame.GetHeaderUInt32(24);

            byte[] extra = frame.ExtraData;
            if (jsonLength <= 0 || jsonLength > extra.Length)
            {
                jsonLength = extra.Length;
            }

            string json = jsonLength > 0
                ? Encoding.UTF8.GetString(extra, 0, jsonLength).TrimEnd('\0')
                : string.Empty;

            int binLen = extra.Length - jsonLength;
            byte[] binary = Array.Empty<byte>();
            if (binLen > 0)
            {
                binary = new byte[binLen];
                Buffer.BlockCopy(extra, jsonLength, binary, 0, binLen);
            }

            return new DhipPacket(sessionId, requestId, json, binary);
        }
    }
}
