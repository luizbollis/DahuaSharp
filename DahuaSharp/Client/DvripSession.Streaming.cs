using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Protocol;
using DahuaSharp.Streaming;

namespace DahuaSharp.Client
{
    public sealed partial class DvripSession
    {
        /// <summary>
        /// Captures a single JPEG snapshot from the specified 0-based channel over DVR-IP (0x11 -> 0xbc chunks).
        /// </summary>
        public async Task<byte[]> GetSnapshotAsync(byte channel = 0, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            var request = DvripMediaProtocol.BuildSnapshotRequestFrame(channel);
            await Transport.SendAsync(request, cancellationToken).ConfigureAwait(false);

            using var ms = new MemoryStream();
            while (true)
            {
                DvripFrame chunk = await Transport.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (chunk.Command != DvripCommand.MediaData)
                {
                    throw new ProtocolException(
                        $"Expected MediaData (0xbc) during snapshot capture, but received 0x{chunk.RawCommand:x2}.");
                }

                if (chunk.ExtraDataLength == 0)
                {
                    return ms.ToArray();
                }

                ms.Write(chunk.ExtraData, 0, chunk.ExtraDataLength);
            }
        }

        /// <summary>
        /// Opens a secondary TCP connection to the DVR, binds it to this session's LoginId (0xf1),
        /// and starts live RealPlay streaming (0x11) for the given 0-based channel and stream subtype.
        /// </summary>
        public async Task<DvripMediaStream> OpenLiveStreamAsync(
            byte channel = 0,
            DvripStreamType streamType = DvripStreamType.Main,
            TimeSpan? connectTimeout = null,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (string.IsNullOrWhiteSpace(Host))
            {
                throw new InvalidOperationException(
                    "Session host is unknown. Use the overload accepting a DvripTransport or connect via DvripSession.ConnectAsync.");
            }

            var mediaTransport = await DvripTransport.ConnectAsync(Host, Port, connectTimeout, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            try
            {
                return await OpenLiveStreamAsync(mediaTransport, channel, streamType, ownsTransport: true, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                mediaTransport.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Binds an existing transport as a secondary DVR-IP media connection (0xf1)
        /// and starts live RealPlay streaming (0x11).
        /// </summary>
        public async Task<DvripMediaStream> OpenLiveStreamAsync(
            DvripTransport mediaTransport,
            byte channel = 0,
            DvripStreamType streamType = DvripStreamType.Main,
            bool ownsTransport = true,
            CancellationToken cancellationToken = default)
        {
            if (mediaTransport == null) throw new ArgumentNullException(nameof(mediaTransport));
            ThrowIfDisposed();

            if (!IsAuthenticated)
            {
                throw new InvalidOperationException("Session must be authenticated before opening a live media stream.");
            }

            // 1. Bind secondary TCP connection with 0xf1 and wait for 0xf1 ACK
            var bindFrame = DvripMediaProtocol.BuildSubConnectionFrame(
                LoginId,
                DvripSubConnectionType.RealPlay,
                channel,
                streamType);
            var ackFrame = await mediaTransport.SendAndReceiveAsync(bindFrame, cancellationToken).ConfigureAwait(false);
            if (ackFrame.Command != DvripCommand.ConnectionRelationship)
            {
                throw new ProtocolException(
                    $"Expected 0xf1 sub-connection ACK, but received 0x{ackFrame.RawCommand:x2}.");
            }

            // 2. Send 0x11 RealPlay START on the CONTROL connection (media 0xbc frames arrive on mediaTransport)
            var startFrame = DvripMediaProtocol.BuildRealPlayFrame(channel, start: true, streamType);
            await Transport.SendAsync(startFrame, cancellationToken).ConfigureAwait(false);

            return new DvripMediaStream(mediaTransport, Transport, channel, streamType, ownsTransport);
        }
    }
}
