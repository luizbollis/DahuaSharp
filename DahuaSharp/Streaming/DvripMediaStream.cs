using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Media;
using DahuaSharp.Protocol;

namespace DahuaSharp.Streaming
{
    /// <summary>
    /// Active DVR-IP live media stream (secondary TCP connection bound with 0xf1 and started with 0x11).
    /// Consumes 0xbc media packets and exposes raw chunks or parsed DHAV frames.
    /// </summary>
    public sealed class DvripMediaStream : IDisposable, IAsyncDisposable
    {
        private readonly DvripTransport _mediaTransport;
        private readonly DvripTransport _controlTransport;
        private readonly bool _ownsMediaTransport;
        private bool _stopped;
        private bool _disposed;

        internal DvripMediaStream(
            DvripTransport mediaTransport,
            DvripTransport controlTransport,
            byte channel,
            DvripStreamType streamType,
            bool ownsMediaTransport = true)
        {
            _mediaTransport = mediaTransport ?? throw new ArgumentNullException(nameof(mediaTransport));
            _controlTransport = controlTransport ?? mediaTransport;
            Channel = channel;
            StreamType = streamType;
            _ownsMediaTransport = ownsMediaTransport;
        }

        public byte Channel { get; }
        public DvripStreamType StreamType { get; }

        /// <summary>
        /// Yields raw ExtraData payload chunks from incoming 0xbc DVR-IP media packets
        /// until the stream ends (EOF, empty 0xbc terminator, or cancellation).
        /// </summary>
        public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadMediaChunksAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            while (!cancellationToken.IsCancellationRequested)
            {
                DvripFrame frame;
                try
                {
                    frame = await _mediaTransport.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (EndOfStreamException)
                {
                    yield break;
                }

                if (frame.Command != DvripCommand.MediaData)
                {
                    continue;
                }

                if (frame.ExtraDataLength == 0)
                {
                    yield break;
                }

                yield return frame.ExtraData;
            }
        }

        /// <summary>
        /// Incrementally parses incoming 0xbc media packets into complete DHAV frames (video/audio/info).
        /// </summary>
        public async IAsyncEnumerable<DhavFrame> ReadDhavFramesAsync(
            bool retainRawFrame = false,
            int maxFrameSize = DhavStreamParser.DefaultMaxFrameSize,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            var parser = new DhavStreamParser(maxFrameSize, retainRawFrame);
            var batch = new List<DhavFrame>();

            await foreach (var chunk in ReadMediaChunksAsync(cancellationToken).ConfigureAwait(false))
            {
                batch.Clear();
                parser.Feed(chunk.Span, batch.Add);

                for (int i = 0; i < batch.Count; i++)
                {
                    yield return batch[i];
                }
            }
        }

        /// <summary>
        /// Sends the 0x11 RealPlay stop command on the control connection.
        /// </summary>
        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed || _stopped) return;
            _stopped = true;

            var stopFrame = DvripMediaProtocol.BuildRealPlayFrame(Channel, start: false, StreamType);
            await _controlTransport.SendAsync(stopFrame, cancellationToken).ConfigureAwait(false);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DvripMediaStream));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsMediaTransport)
            {
                _mediaTransport.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsMediaTransport)
            {
                await _mediaTransport.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
