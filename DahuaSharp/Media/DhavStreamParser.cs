using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using DahuaSharp.Protocol;

namespace DahuaSharp.Media
{
    /// <summary>
    /// Incremental streaming parser for the Dahua DHAV ("DHAV" ... "dhav") media container.
    /// Handles arbitrary TCP/chunk fragmentation and automatically resynchronizes past corrupted bytes.
    /// </summary>
    public sealed class DhavStreamParser
    {
        public const int DefaultMaxFrameSize = 8 * 1024 * 1024; // 8 MiB
        private static readonly byte[] HeaderMagic = { (byte)'D', (byte)'H', (byte)'A', (byte)'V' };
        private static readonly byte[] TrailerMagic = { (byte)'d', (byte)'h', (byte)'a', (byte)'v' };

        private static readonly int[] AudioSampleRateTable =
        {
            4000, 8000, 11025, 16000, 20000, 22050, 32000, 44100, 48000, 64000,
            8000, 16000, 32000, 48000
        };

        private byte[] _buffer = new byte[64 * 1024];
        private int _bufferedLength;

        public DhavStreamParser(int maxFrameSize = DefaultMaxFrameSize, bool retainRawFrame = false)
        {
            if (maxFrameSize < DhavFrame.MinFrameSize)
            {
                throw new ArgumentOutOfRangeException(nameof(maxFrameSize));
            }
            MaxFrameSize = maxFrameSize;
            RetainRawFrame = retainRawFrame;
        }

        public int MaxFrameSize { get; }
        public bool RetainRawFrame { get; }

        public long FramesParsed { get; private set; }
        public long ResyncEvents { get; private set; }
        public long DiscardedBytes { get; private set; }
        public int BufferedBytes => _bufferedLength;

        public void Reset()
        {
            _bufferedLength = 0;
        }

        public IReadOnlyList<DhavFrame> Push(ReadOnlySpan<byte> chunk)
        {
            var frames = new List<DhavFrame>();
            Feed(chunk, frames.Add);
            return frames;
        }

        public void Feed(ReadOnlySpan<byte> chunk, Action<DhavFrame> onFrame)
        {
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));

            if (!chunk.IsEmpty)
            {
                EnsureCapacity(_bufferedLength + chunk.Length);
                chunk.CopyTo(_buffer.AsSpan(_bufferedLength));
                _bufferedLength += chunk.Length;
            }

            int offset = 0;
            while (_bufferedLength - offset >= 4)
            {
                var remaining = _buffer.AsSpan(offset, _bufferedLength - offset);
                int magicIdx = remaining.IndexOf(HeaderMagic);

                if (magicIdx < 0)
                {
                    // Keep last 3 bytes in case "DHAV" is split across chunks
                    int discard = Math.Max(0, remaining.Length - 3);
                    if (discard > 0)
                    {
                        offset += discard;
                        DiscardedBytes += discard;
                        ResyncEvents++;
                    }
                    break;
                }

                if (magicIdx > 0)
                {
                    offset += magicIdx;
                    DiscardedBytes += magicIdx;
                    ResyncEvents++;
                    remaining = _buffer.AsSpan(offset, _bufferedLength - offset);
                }

                // Wait for full 24-byte base header
                if (remaining.Length < DhavFrame.BaseHeaderSize)
                {
                    break;
                }

                uint frameLengthU32 = BinaryPrimitives.ReadUInt32LittleEndian(remaining.Slice(12, 4));
                byte extLen = remaining[22];

                bool headerSane =
                    frameLengthU32 >= (uint)(DhavFrame.BaseHeaderSize + extLen + DhavFrame.TrailerSize) &&
                    frameLengthU32 <= (uint)MaxFrameSize;

                if (!headerSane)
                {
                    // False "DHAV" signature inside garbage; advance past magic and resync
                    offset += 4;
                    DiscardedBytes += 4;
                    ResyncEvents++;
                    continue;
                }

                int frameLength = (int)frameLengthU32;
                if (remaining.Length < frameLength)
                {
                    // Wait for more bytes to arrive
                    break;
                }

                // Verify trailer magic "dhav" and trailing frame length
                var frameSpan = remaining.Slice(0, frameLength);
                var trailerSpan = frameSpan.Slice(frameLength - DhavFrame.TrailerSize, DhavFrame.TrailerSize);
                bool trailerValid =
                    trailerSpan.Slice(0, 4).SequenceEqual(TrailerMagic) &&
                    BinaryPrimitives.ReadUInt32LittleEndian(trailerSpan.Slice(4, 4)) == frameLengthU32;

                if (!trailerValid)
                {
                    // Corrupted frame or false header match; step past "DHAV" and keep scanning
                    offset += 4;
                    DiscardedBytes += 4;
                    ResyncEvents++;
                    continue;
                }

                DhavFrame parsed = ParseValidatedFrame(frameSpan);
                FramesParsed++;
                offset += frameLength;
                onFrame(parsed);
            }

            if (offset > 0)
            {
                int leftover = _bufferedLength - offset;
                if (leftover > 0)
                {
                    Buffer.BlockCopy(_buffer, offset, _buffer, 0, leftover);
                }
                _bufferedLength = leftover;
            }
        }

        public async IAsyncEnumerable<DhavFrame> ReadFramesAsync(
            Stream stream,
            int readBufferSize = 32 * 1024,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (readBufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(readBufferSize));

            var ioBuffer = new byte[readBufferSize];
            var batch = new List<DhavFrame>();

            while (true)
            {
                int read = await stream.ReadAsync(ioBuffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0) yield break;

                batch.Clear();
                Feed(ioBuffer.AsSpan(0, read), batch.Add);

                for (int i = 0; i < batch.Count; i++)
                {
                    yield return batch[i];
                }
            }
        }

        private DhavFrame ParseValidatedFrame(ReadOnlySpan<byte> frame)
        {
            var frameType = (DhavFrameType)frame[4];
            byte subType = frame[5];
            byte channel = frame[6];
            byte subFrameIndex = frame[7];
            uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(8, 4));
            int totalLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(12, 4));
            uint rawTs = BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(16, 4));
            ushort tsMs = BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(20, 2));
            byte extLen = frame[22];
            byte checksum = frame[23];
            bool checksumValid = checksum == DhavFrame.ComputeHeaderChecksum(frame.Slice(0, 23));

            DateTime? timestamp = DahuaTimeCodec.TryDecode(rawTs, out DateTime dt) ? dt : null;

            ReadOnlySpan<byte> extSpan = frame.Slice(DhavFrame.BaseHeaderSize, extLen);
            ParseExtendedHeaders(
                extSpan,
                out int? width,
                out int? height,
                out int? frameRate,
                out DhavVideoCodec videoCodec,
                out DhavAudioCodec audioCodec,
                out int? audioChannels,
                out int? audioSampleRate);

            int payloadOffset = DhavFrame.BaseHeaderSize + extLen;
            int payloadLength = totalLength - payloadOffset - DhavFrame.TrailerSize;

            byte[] extBytes = extLen > 0 ? extSpan.ToArray() : Array.Empty<byte>();
            byte[] payloadBytes = payloadLength > 0 ? frame.Slice(payloadOffset, payloadLength).ToArray() : Array.Empty<byte>();
            byte[] rawBytes = RetainRawFrame ? frame.ToArray() : Array.Empty<byte>();

            return new DhavFrame
            {
                FrameType = frameType,
                SubType = subType,
                Channel = channel,
                SubFrameIndex = subFrameIndex,
                Sequence = sequence,
                TotalLength = totalLength,
                RawTimestamp = rawTs,
                Timestamp = timestamp,
                TimestampMs = tsMs,
                HeaderChecksum = checksum,
                ChecksumValid = checksumValid,
                Width = width,
                Height = height,
                FrameRate = frameRate,
                VideoCodec = videoCodec,
                AudioCodec = audioCodec,
                AudioChannels = audioChannels,
                AudioSampleRate = audioSampleRate,
                ExtendedHeader = extBytes,
                Payload = payloadBytes,
                RawFrame = rawBytes
            };
        }

        private static void ParseExtendedHeaders(
            ReadOnlySpan<byte> ext,
            out int? width,
            out int? height,
            out int? frameRate,
            out DhavVideoCodec videoCodec,
            out DhavAudioCodec audioCodec,
            out int? audioChannels,
            out int? audioSampleRate)
        {
            width = null;
            height = null;
            frameRate = null;
            videoCodec = DhavVideoCodec.Unknown;
            audioCodec = DhavAudioCodec.Unknown;
            audioChannels = null;
            audioSampleRate = null;

            int pos = 0;
            while (pos < ext.Length)
            {
                byte tag = ext[pos];
                int rem = ext.Length - pos;

                switch (tag)
                {
                    case 0x80: // Video size (4 bytes: tag, codec, w/8, h/8)
                        if (rem < 4) return;
                        if (videoCodec == DhavVideoCodec.Unknown)
                        {
                            videoCodec = MapVideoCodec(ext[pos + 1]);
                        }
                        if (!width.HasValue && ext[pos + 2] > 0) width = ext[pos + 2] * 8;
                        if (!height.HasValue && ext[pos + 3] > 0) height = ext[pos + 3] * 8;
                        pos += 4;
                        break;

                    case 0x81: // Playback/video codec & FPS (4 bytes: tag, gop/info, codec, fps)
                        if (rem < 4) return;
                        var mapped = MapVideoCodec(ext[pos + 2]);
                        if (mapped != DhavVideoCodec.Unknown) videoCodec = mapped;
                        if (ext[pos + 3] > 0) frameRate = ext[pos + 3];
                        pos += 4;
                        break;

                    case 0x82: // High-resolution video dimensions (8 bytes: tag, 3 reserved bytes, w LE16, h LE16)
                        if (rem < 8) return;
                        int w16 = BinaryPrimitives.ReadUInt16LittleEndian(ext.Slice(pos + 4, 2));
                        int h16 = BinaryPrimitives.ReadUInt16LittleEndian(ext.Slice(pos + 6, 2));
                        if (w16 > 0) width = w16;
                        if (h16 > 0) height = h16;
                        pos += 8;
                        break;

                    case 0x83: // Audio format (4 bytes: tag, channels, codec, sampleRateIndex)
                        if (rem < 4) return;
                        audioChannels = ext[pos + 1] > 0 ? ext[pos + 1] : 1;
                        audioCodec = MapAudioCodec(ext[pos + 2]);
                        byte srIdx = ext[pos + 3];
                        if (srIdx < AudioSampleRateTable.Length)
                        {
                            audioSampleRate = AudioSampleRateTable[srIdx];
                        }
                        pos += 4;
                        break;

                    case 0x94: // 4-byte stream/frame flags (e.g. 94 02 00 00)
                        if (rem < 4) return;
                        pos += 4;
                        break;

                    case 0x88:
                    case 0x84:
                    case 0x85:
                    case 0x86:
                    case 0x89:
                    case 0x8c:
                    case 0x8e:
                    case 0x90:
                    case 0x91:
                    case 0x92:
                    case 0x93:
                    case 0x95:
                    case 0x9a:
                    case 0x9b:
                    case 0x9c:
                    case 0xa0:
                    case 0xb1:
                    case 0xb5:
                        if (rem < 8) return;
                        pos += 8;
                        break;

                    case 0xb0: // Variable-length metadata (tag, reserved, len LE16, payload...)
                        if (rem < 4) return;
                        int varLen = BinaryPrimitives.ReadUInt16LittleEndian(ext.Slice(pos + 2, 2));
                        int advance = 4 + varLen;
                        if (advance <= 0 || advance > rem) return;
                        pos += advance;
                        break;

                    default:
                        // Unknown extended header tag; stop parsing metadata safely (payload offset is exact via extLen)
                        return;
                }
            }
        }

        private static DhavVideoCodec MapVideoCodec(byte code)
        {
            switch (code)
            {
                case 0x01:
                    return DhavVideoCodec.Mpeg4;
                case 0x02:
                case 0x08:
                    return DhavVideoCodec.H264;
                case 0x03:
                    return DhavVideoCodec.Mjpeg;
                case 0x04:
                    return DhavVideoCodec.Mpeg2;
                case 0x0c:
                    return DhavVideoCodec.H265;
                default:
                    return DhavVideoCodec.Unknown;
            }
        }

        private static DhavAudioCodec MapAudioCodec(byte code)
        {
            switch (code)
            {
                case 0x07:
                case 0x0e:
                    return DhavAudioCodec.G711A;
                case 0x0a:
                case 0x16:
                    return DhavAudioCodec.G711U;
                case 0x1a:
                    return DhavAudioCodec.Aac;
                case 0x1c:
                    return DhavAudioCodec.Pcm;
                case 0x15:
                    return DhavAudioCodec.Adpcm;
                default:
                    return DhavAudioCodec.Unknown;
            }
        }

        private void EnsureCapacity(int required)
        {
            if (required <= _buffer.Length) return;
            int newSize = Math.Max(_buffer.Length * 2, required);
            Array.Resize(ref _buffer, newSize);
        }
    }
}
