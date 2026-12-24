using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DahuaSharp.Protocol
{
    /// <summary>
    /// Canonical 32-byte header + optional variable-length ExtraData frame used by DVR-IP (port 37777).
    /// Layout:
    ///   [0]      Command opcode
    ///   [1..3]   Header flags / version bytes (e.g. 0x00, 0x00, 0x58 in many server responses)
    ///   [4..7]   ExtraData length (Int32, little-endian)
    ///   [8..31]  24 bytes of command-specific header parameters
    ///   [32..]   ExtraData payload (length = bytes [4..7])
    /// </summary>
    public sealed class DvripFrame
    {
        public const int HeaderSize = 32;
        public const int DefaultMaxExtraDataLength = 16 * 1024 * 1024; // 16 MiB

        private readonly byte[] _header;
        private byte[] _extraData;

        public DvripFrame(DvripCommand command, byte[] extraData = null)
            : this((byte)command, extraData)
        {
        }

        public DvripFrame(byte command, byte[] extraData = null)
        {
            _header = new byte[HeaderSize];
            _header[0] = command;
            _extraData = extraData ?? Array.Empty<byte>();
            BinaryPrimitives.WriteInt32LittleEndian(_header.AsSpan(4, 4), _extraData.Length);
        }

        private DvripFrame(byte[] header, byte[] extraData)
        {
            _header = header;
            _extraData = extraData;
        }

        public byte RawCommand => _header[0];

        public DvripCommand Command => (DvripCommand)_header[0];

        public ReadOnlySpan<byte> HeaderSpan => _header;

        public byte[] ExtraData
        {
            get => _extraData;
            set
            {
                _extraData = value ?? Array.Empty<byte>();
                BinaryPrimitives.WriteInt32LittleEndian(_header.AsSpan(4, 4), _extraData.Length);
            }
        }

        public int ExtraDataLength => _extraData.Length;

        public byte GetHeaderByte(int offset)
        {
            ValidateHeaderRange(offset, 1);
            return _header[offset];
        }

        public void SetHeaderByte(int offset, byte value)
        {
            ValidateHeaderRange(offset, 1);
            _header[offset] = value;
        }

        public ushort GetHeaderUInt16(int offset)
        {
            ValidateHeaderRange(offset, 2);
            return BinaryPrimitives.ReadUInt16LittleEndian(_header.AsSpan(offset, 2));
        }

        public void SetHeaderUInt16(int offset, ushort value)
        {
            ValidateHeaderRange(offset, 2);
            BinaryPrimitives.WriteUInt16LittleEndian(_header.AsSpan(offset, 2), value);
        }

        public int GetHeaderInt32(int offset)
        {
            ValidateHeaderRange(offset, 4);
            return BinaryPrimitives.ReadInt32LittleEndian(_header.AsSpan(offset, 4));
        }

        public void SetHeaderInt32(int offset, int value)
        {
            ValidateHeaderRange(offset, 4);
            BinaryPrimitives.WriteInt32LittleEndian(_header.AsSpan(offset, 4), value);
        }

        public uint GetHeaderUInt32(int offset)
        {
            ValidateHeaderRange(offset, 4);
            return BinaryPrimitives.ReadUInt32LittleEndian(_header.AsSpan(offset, 4));
        }

        public void SetHeaderUInt32(int offset, uint value)
        {
            ValidateHeaderRange(offset, 4);
            BinaryPrimitives.WriteUInt32LittleEndian(_header.AsSpan(offset, 4), value);
        }

        public byte[] GetHeaderBytes(int offset, int length)
        {
            ValidateHeaderRange(offset, length);
            var result = new byte[length];
            Buffer.BlockCopy(_header, offset, result, 0, length);
            return result;
        }

        public void SetHeaderBytes(int offset, ReadOnlySpan<byte> data)
        {
            ValidateHeaderRange(offset, data.Length);
            data.CopyTo(_header.AsSpan(offset, data.Length));
        }

        public string GetHeaderAsciiString(int offset, int maxLength)
        {
            ValidateHeaderRange(offset, maxLength);
            var slice = _header.AsSpan(offset, maxLength);
            int nullIdx = slice.IndexOf((byte)0);
            if (nullIdx >= 0)
            {
                slice = slice.Slice(0, nullIdx);
            }
            return Encoding.ASCII.GetString(slice);
        }

        public void SetHeaderAsciiString(int offset, int maxLength, string value)
        {
            ValidateHeaderRange(offset, maxLength);
            _header.AsSpan(offset, maxLength).Clear();
            if (string.IsNullOrEmpty(value)) return;
            var bytes = Encoding.ASCII.GetBytes(value);
            int copyLen = Math.Min(bytes.Length, maxLength);
            bytes.AsSpan(0, copyLen).CopyTo(_header.AsSpan(offset, copyLen));
        }

        public string GetExtraDataString(Encoding encoding = null)
        {
            if (_extraData.Length == 0) return string.Empty;
            var enc = encoding ?? Encoding.UTF8;
            return enc.GetString(_extraData).TrimEnd('\0');
        }

        public byte[] ToBytes()
        {
            var buffer = new byte[HeaderSize + _extraData.Length];
            Buffer.BlockCopy(_header, 0, buffer, 0, HeaderSize);
            if (_extraData.Length > 0)
            {
                Buffer.BlockCopy(_extraData, 0, buffer, HeaderSize, _extraData.Length);
            }
            return buffer;
        }

        public async Task WriteToAsync(Stream stream, CancellationToken cancellationToken = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));

            await stream.WriteAsync(_header.AsMemory(0, HeaderSize), cancellationToken).ConfigureAwait(false);
            if (_extraData.Length > 0)
            {
                await stream.WriteAsync(_extraData.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public static async Task<DvripFrame> ReadFromAsync(
            Stream stream,
            int maxExtraDataLength = DefaultMaxExtraDataLength,
            CancellationToken cancellationToken = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (maxExtraDataLength < 0) throw new ArgumentOutOfRangeException(nameof(maxExtraDataLength));

            var header = new byte[HeaderSize];
            await stream.ReadExactAsync(header.AsMemory(), cancellationToken).ConfigureAwait(false);

            uint rawLength = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            if (rawLength > (uint)maxExtraDataLength)
            {
                throw new ProtocolException(
                    $"DVR-IP frame 0x{header[0]:x2} declares ExtraDataLength={rawLength} bytes, exceeding maximum allowed {maxExtraDataLength} bytes.");
            }

            byte[] extraData;
            if (rawLength == 0)
            {
                extraData = Array.Empty<byte>();
            }
            else
            {
                extraData = new byte[rawLength];
                await stream.ReadExactAsync(extraData.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            return new DvripFrame(header, extraData);
        }

        private static void ValidateHeaderRange(int offset, int length)
        {
            if (offset < 0 || length < 0 || offset + length > HeaderSize)
            {
                throw new ArgumentOutOfRangeException(nameof(offset),
                    $"Header range [{offset}..{offset + length}) is outside the 32-byte DVR-IP header.");
            }
        }
    }
}
