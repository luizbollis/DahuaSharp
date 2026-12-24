using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Ptz;

namespace DahuaSharp.Client
{
    public sealed partial class DvripSession
    {
        public async Task SendPtzCommandAsync(
            byte channel,
            DvripPtzCommand command,
            byte param1 = 0,
            byte param2 = 0,
            byte param3 = 0,
            bool stop = false,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var frame = DvripPtzProtocol.BuildPtzFrame(channel, command, param1, param2, param3, stop);
            await Transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }

        public async Task StartPtzMoveAsync(
            byte channel,
            DvripPtzCommand direction,
            byte speed = 4,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var frame = DvripPtzProtocol.BuildMoveFrame(channel, direction, speed, stop: false);
            await Transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }

        public async Task StopPtzMoveAsync(
            byte channel,
            DvripPtzCommand direction,
            byte speed = 4,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var frame = DvripPtzProtocol.BuildMoveFrame(channel, direction, speed, stop: true);
            await Transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }

        public async Task GotoPresetAsync(byte channel, byte presetIndex, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var frame = DvripPtzProtocol.BuildPresetFrame(channel, DvripPtzCommand.GotoPreset, presetIndex);
            await Transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }

        public async Task SetPresetAsync(byte channel, byte presetIndex, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var frame = DvripPtzProtocol.BuildPresetFrame(channel, DvripPtzCommand.SetPreset, presetIndex);
            await Transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }

        public async Task ClearPresetAsync(byte channel, byte presetIndex, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var frame = DvripPtzProtocol.BuildPresetFrame(channel, DvripPtzCommand.ClearPreset, presetIndex);
            await Transport.SendAsync(frame, cancellationToken).ConfigureAwait(false);
        }
    }
}
