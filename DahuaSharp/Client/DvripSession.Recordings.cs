using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Protocol;
using DahuaSharp.Recordings;
using DahuaSharp.Streaming;

namespace DahuaSharp.Client
{
    public sealed partial class DvripSession
    {
        /// <summary>
        /// Queries recorded segments on the DVR over binary DVR-IP (0xa5 -> 0xb5).
        /// </summary>
        public async Task<IReadOnlyList<DahuaRecordingInfo>> QueryRecordsAsync(
            byte channel,
            DateTime startTime,
            DateTime endTime,
            DvripRecordType recordType = DvripRecordType.All,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var request = DvripRecordProtocol.BuildQueryRecordsFrame(channel, startTime, endTime, recordType);
            var response = await Transport.SendAndReceiveAsync(request, cancellationToken).ConfigureAwait(false);
            return DvripRecordProtocol.ParseQueryRecordsResponse(response);
        }

        /// <summary>
        /// Opens a secondary TCP connection (0xf1) and starts recorded playback or download (0xc2)
        /// for the given channel and time range, returning a DvripMediaStream yielding DHAV frames.
        /// </summary>
        public async Task<DvripMediaStream> OpenPlaybackStreamAsync(
            byte channel,
            DateTime startTime,
            DateTime endTime,
            DvripPlaybackMode mode = DvripPlaybackMode.PlaybackByTime,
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
                return await OpenPlaybackStreamAsync(
                    mediaTransport,
                    channel,
                    startTime,
                    endTime,
                    mode,
                    ownsTransport: true,
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                mediaTransport.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Binds an existing transport (0xf1) and starts recorded playback/download (0xc2).
        /// </summary>
        public async Task<DvripMediaStream> OpenPlaybackStreamAsync(
            DvripTransport mediaTransport,
            byte channel,
            DateTime startTime,
            DateTime endTime,
            DvripPlaybackMode mode = DvripPlaybackMode.PlaybackByTime,
            bool ownsTransport = true,
            CancellationToken cancellationToken = default)
        {
            if (mediaTransport == null) throw new ArgumentNullException(nameof(mediaTransport));
            ThrowIfDisposed();

            if (!IsAuthenticated)
            {
                throw new InvalidOperationException("Session must be authenticated before opening playback/download.");
            }

            var subType = mode == DvripPlaybackMode.DownloadByTime
                ? DvripSubConnectionType.Download
                : DvripSubConnectionType.Playback;

            var bindFrame = DvripMediaProtocol.BuildSubConnectionFrame(LoginId, subType, channel);
            await mediaTransport.SendAsync(bindFrame, cancellationToken).ConfigureAwait(false);

            var playbackFrame = DvripRecordProtocol.BuildPlaybackByTimeFrame(channel, startTime, endTime, mode);
            await mediaTransport.SendAsync(playbackFrame, cancellationToken).ConfigureAwait(false);

            return new DvripMediaStream(mediaTransport, Transport, channel, DvripStreamType.Main, ownsTransport);
        }

        /// <summary>
        /// Downloads a recorded time range into the destination stream (raw DHAV/.dav bytes),
        /// optionally reporting total bytes written via IProgress&lt;long&gt;.
        /// </summary>
        public async Task<long> DownloadRecordingAsync(
            byte channel,
            DateTime startTime,
            DateTime endTime,
            Stream destination,
            IProgress<long> progress = null,
            TimeSpan? connectTimeout = null,
            CancellationToken cancellationToken = default)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));

            await using var stream = await OpenPlaybackStreamAsync(
                channel,
                startTime,
                endTime,
                DvripPlaybackMode.DownloadByTime,
                connectTimeout,
                cancellationToken).ConfigureAwait(false);

            long totalBytes = 0;
            await foreach (var chunk in stream.ReadMediaChunksAsync(cancellationToken).ConfigureAwait(false))
            {
                await destination.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                totalBytes += chunk.Length;
                progress?.Report(totalBytes);
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            return totalBytes;
        }
    }
}
