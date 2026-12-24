using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DahuaSharp.Media
{
    public sealed class DhavDemuxStats
    {
        public long VideoFrames { get; internal set; }
        public long KeyFrames { get; internal set; }
        public long SkippedVideoFramesBeforeKeyFrame { get; internal set; }
        public long AudioFrames { get; internal set; }
        public long OtherFrames { get; internal set; }
        public long VideoBytes { get; internal set; }
        public long AudioBytes { get; internal set; }
        public long ResyncEvents { get; internal set; }
        public long DiscardedBytes { get; internal set; }
    }

    /// <summary>
    /// Demultiplexes a DHAV stream into raw video elementary stream (H.264/H.265 Annex-B),
    /// raw audio stream, and/or clean .dav frames.
    /// </summary>
    public sealed class DhavDemuxer
    {
        private readonly Stream _videoOutput;
        private readonly Stream _audioOutput;
        private readonly Stream _rawDavOutput;
        private readonly bool _waitForKeyFrame;
        private bool _keyFrameSeen;

        public DhavDemuxer(
            Stream videoOutput = null,
            Stream audioOutput = null,
            Stream rawDavOutput = null,
            bool waitForKeyFrame = true)
        {
            _videoOutput = videoOutput;
            _audioOutput = audioOutput;
            _rawDavOutput = rawDavOutput;
            _waitForKeyFrame = waitForKeyFrame;
        }

        public DhavDemuxStats Stats { get; } = new DhavDemuxStats();

        public async Task ProcessFrameAsync(DhavFrame frame, CancellationToken cancellationToken = default)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            if (_rawDavOutput != null && frame.RawFrame.Length > 0)
            {
                await _rawDavOutput.WriteAsync(frame.RawFrame.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            if (frame.IsVideo)
            {
                if (frame.IsKeyFrame)
                {
                    _keyFrameSeen = true;
                    Stats.KeyFrames++;
                }

                if (_waitForKeyFrame && !_keyFrameSeen)
                {
                    Stats.SkippedVideoFramesBeforeKeyFrame++;
                    return;
                }

                Stats.VideoFrames++;
                if (_videoOutput != null && frame.Payload.Length > 0)
                {
                    await _videoOutput.WriteAsync(frame.Payload.AsMemory(), cancellationToken).ConfigureAwait(false);
                    Stats.VideoBytes += frame.Payload.Length;
                }
            }
            else if (frame.IsAudio)
            {
                Stats.AudioFrames++;
                if (_audioOutput != null && frame.Payload.Length > 0)
                {
                    await _audioOutput.WriteAsync(frame.Payload.AsMemory(), cancellationToken).ConfigureAwait(false);
                    Stats.AudioBytes += frame.Payload.Length;
                }
            }
            else
            {
                Stats.OtherFrames++;
            }
        }

        public async Task<DhavDemuxStats> DemuxAsync(
            Stream input,
            int maxFrameSize = DhavStreamParser.DefaultMaxFrameSize,
            CancellationToken cancellationToken = default)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));

            var parser = new DhavStreamParser(maxFrameSize, retainRawFrame: _rawDavOutput != null);
            await foreach (var frame in parser.ReadFramesAsync(input, cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                await ProcessFrameAsync(frame, cancellationToken).ConfigureAwait(false);
            }

            Stats.ResyncEvents = parser.ResyncEvents;
            Stats.DiscardedBytes = parser.DiscardedBytes;
            return Stats;
        }
    }
}
