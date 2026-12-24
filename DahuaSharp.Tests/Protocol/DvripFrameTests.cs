using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Protocol;
using Xunit;

namespace DahuaSharp.Tests.Protocol
{
    public class DvripFrameTests
    {
        [Fact]
        public async Task RoundTrip_WithParametersAndExtraData_PreservesBytes()
        {
            var payload = Encoding.UTF8.GetBytes("Camera 1&&Camera 2&&Camera 3");
            var frame = new DvripFrame(DvripCommand.ChannelTitlesResponse, payload);
            frame.SetHeaderByte(3, 0x58);
            frame.SetHeaderByte(8, 0x08);
            frame.SetHeaderInt32(16, 42);
            frame.SetHeaderAsciiString(20, 8, "DHVR");

            using var ms = new MemoryStream();
            await frame.WriteToAsync(ms);
            Assert.Equal(DvripFrame.HeaderSize + payload.Length, ms.Length);

            ms.Position = 0;
            var parsed = await DvripFrame.ReadFromAsync(ms);

            Assert.Equal(DvripCommand.ChannelTitlesResponse, parsed.Command);
            Assert.Equal(0x58, parsed.GetHeaderByte(3));
            Assert.Equal(0x08, parsed.GetHeaderByte(8));
            Assert.Equal(42, parsed.GetHeaderInt32(16));
            Assert.Equal("DHVR", parsed.GetHeaderAsciiString(20, 8));
            Assert.Equal(payload.Length, parsed.ExtraDataLength);
            Assert.Equal("Camera 1&&Camera 2&&Camera 3", parsed.GetExtraDataString());
            Assert.Equal(frame.ToBytes(), parsed.ToBytes());
        }

        [Fact]
        public async Task ReadFromAsync_RealCapture_SerialNumber_0xB4()
        {
            // Real capture from Docs/Conversation (a4 subtype 0x07 -> b4 serial PA2HA04002996)
            byte[] capture =
            {
                0xb4, 0x00, 0x00, 0x58, 0x16, 0x00, 0x00, 0x00,
                0x07, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x50, 0x41, 0x32, 0x48, 0x41, 0x30, 0x34, 0x30,
                0x30, 0x32, 0x39, 0x39, 0x36, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00
            };

            using var ms = new MemoryStream(capture);
            var frame = await DvripFrame.ReadFromAsync(ms);

            Assert.Equal(DvripCommand.SystemInfoResponse, frame.Command);
            Assert.Equal(0x07, frame.GetHeaderByte(8));
            Assert.Equal(0x16, frame.ExtraDataLength);
            Assert.Equal("PA2HA04002996", frame.GetExtraDataString(Encoding.ASCII));
        }

        [Fact]
        public async Task ReadFromAsync_RealCapture_IntelbrasVersion_0xB4()
        {
            // Real capture from Docs/Conversation (a4 subtype 0x08 -> b4 version 2.606.IB24.0)
            byte[] capture =
            {
                0xb4, 0x00, 0x00, 0x58, 0x0d, 0x00, 0x00, 0x00,
                0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x32, 0x2e, 0x36, 0x30, 0x36, 0x2e, 0x49, 0x42,
                0x32, 0x34, 0x2e, 0x30, 0x00
            };

            using var ms = new MemoryStream(capture);
            var frame = await DvripFrame.ReadFromAsync(ms);

            Assert.Equal(DvripCommand.SystemInfoResponse, frame.Command);
            Assert.Equal(0x08, frame.GetHeaderByte(8));
            Assert.Equal("2.606.IB24.0", frame.GetExtraDataString(Encoding.ASCII));
        }

        [Fact]
        public async Task ReadFromAsync_RealCapture_JsonRpcFrame_0xF6()
        {
            // Real capture from Docs/Conversation (f6 JSON-RPC over DVR-IP, id=555, session=36)
            byte[] capture =
            {
                0xf6, 0x00, 0x00, 0x00, 0x5d, 0x00, 0x00, 0x00,
                0x2b, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x5d, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x24, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x7b, 0x20, 0x22, 0x69, 0x64, 0x22, 0x20, 0x3a,
                0x20, 0x35, 0x35, 0x35, 0x2c, 0x20, 0x22, 0x6d,
                0x65, 0x74, 0x68, 0x6f, 0x64, 0x22, 0x20, 0x3a,
                0x20, 0x22, 0x4c, 0x6f, 0x67, 0x69, 0x63, 0x44,
                0x65, 0x76, 0x69, 0x63, 0x65, 0x4d, 0x61, 0x6e,
                0x61, 0x67, 0x65, 0x72, 0x2e, 0x6c, 0x69, 0x73,
                0x74, 0x4d, 0x65, 0x74, 0x68, 0x6f, 0x64, 0x22,
                0x2c, 0x20, 0x22, 0x70, 0x61, 0x72, 0x61, 0x6d,
                0x73, 0x22, 0x20, 0x3a, 0x20, 0x6e, 0x75, 0x6c,
                0x6c, 0x2c, 0x20, 0x22, 0x73, 0x65, 0x73, 0x73,
                0x69, 0x6f, 0x6e, 0x22, 0x20, 0x3a, 0x20, 0x33,
                0x36, 0x20, 0x7d, 0x0a, 0x00
            };

            // Simulate extreme TCP fragmentation (3 bytes per ReadAsync call)
            using var fragmented = new FragmentedReadStream(capture, maxChunkSize: 3);
            var frame = await DvripFrame.ReadFromAsync(fragmented);

            Assert.Equal(DvripCommand.JsonRpc, frame.Command);
            Assert.Equal(0x5d, frame.ExtraDataLength);
            Assert.Equal(555, frame.GetHeaderInt32(8));
            Assert.Equal(36, frame.GetHeaderInt32(24));
            Assert.Contains("LogicDeviceManager.listMethod", frame.GetExtraDataString());
        }

        [Fact]
        public async Task ReadFromAsync_ExceedingMaxExtraDataLength_ThrowsProtocolException()
        {
            var header = new byte[DvripFrame.HeaderSize];
            header[0] = (byte)DvripCommand.SystemInfoResponse;
            header[4] = 0x00;
            header[5] = 0x10; // 4096 bytes

            using var ms = new MemoryStream(header);
            await Assert.ThrowsAsync<ProtocolException>(() =>
                DvripFrame.ReadFromAsync(ms, maxExtraDataLength: 1024));
        }

        [Fact]
        public async Task ReadFromAsync_EmptyStream_ThrowsEndOfStreamException()
        {
            using var ms = new MemoryStream();
            await Assert.ThrowsAsync<EndOfStreamException>(() => DvripFrame.ReadFromAsync(ms));
        }

        [Fact]
        public async Task ReadFromAsync_TruncatedPayload_ThrowsProtocolException()
        {
            var frame = new DvripFrame(DvripCommand.SystemInfoResponse, new byte[] { 1, 2, 3, 4, 5, 6 });
            var raw = frame.ToBytes();

            // Cut off last 2 bytes of payload
            using var ms = new MemoryStream(raw, 0, raw.Length - 2);
            await Assert.ThrowsAsync<ProtocolException>(() => DvripFrame.ReadFromAsync(ms));
        }

        private sealed class FragmentedReadStream : Stream
        {
            private readonly byte[] _data;
            private readonly int _maxChunkSize;
            private int _position;

            public FragmentedReadStream(byte[] data, int maxChunkSize)
            {
                _data = data;
                _maxChunkSize = maxChunkSize;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _data.Length;
            public override long Position { get => _position; set => throw new NotSupportedException(); }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int available = _data.Length - _position;
                if (available <= 0) return 0;
                int toCopy = Math.Min(Math.Min(count, _maxChunkSize), available);
                Buffer.BlockCopy(_data, _position, buffer, offset, toCopy);
                _position += toCopy;
                return toCopy;
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int available = _data.Length - _position;
                if (available <= 0) return ValueTask.FromResult(0);
                int toCopy = Math.Min(Math.Min(buffer.Length, _maxChunkSize), available);
                _data.AsSpan(_position, toCopy).CopyTo(buffer.Span);
                _position += toCopy;
                return ValueTask.FromResult(toCopy);
            }

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
