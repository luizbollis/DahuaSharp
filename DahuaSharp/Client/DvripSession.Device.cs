using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Device;
using DahuaSharp.Protocol;

namespace DahuaSharp.Client
{
    public sealed partial class DvripSession
    {
        public async Task<DvripFrame> QuerySystemInfoRawAsync(
            DvripSysInfoType infoType,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var request = DvripDeviceProtocol.BuildQuerySystemInfoFrame(infoType);
            return await Transport.SendAndReceiveAsync(request, cancellationToken).ConfigureAwait(false);
        }

        public async Task<string> GetSerialNumberAsync(CancellationToken cancellationToken = default)
        {
            var response = await QuerySystemInfoRawAsync(DvripSysInfoType.SerialNumber, cancellationToken).ConfigureAwait(false);
            return DvripDeviceProtocol.ParseSystemInfoString(response, DvripSysInfoType.SerialNumber);
        }

        public async Task<string> GetSoftwareVersionAsync(CancellationToken cancellationToken = default)
        {
            var response = await QuerySystemInfoRawAsync(DvripSysInfoType.SoftwareVersion, cancellationToken).ConfigureAwait(false);
            return DvripDeviceProtocol.ParseSystemInfoString(response, DvripSysInfoType.SoftwareVersion);
        }

        public async Task<string> GetDeviceTypeNameAsync(CancellationToken cancellationToken = default)
        {
            var response = await QuerySystemInfoRawAsync(DvripSysInfoType.DeviceType, cancellationToken).ConfigureAwait(false);
            return DvripDeviceProtocol.ParseSystemInfoString(response, DvripSysInfoType.DeviceType);
        }

        public async Task<DvripVersionInfo> GetVersionInfoAsync(CancellationToken cancellationToken = default)
        {
            var response = await QuerySystemInfoRawAsync(DvripSysInfoType.VersionInfo, cancellationToken).ConfigureAwait(false);
            return DvripDeviceProtocol.ParseVersionInfo(response);
        }

        public async Task<IReadOnlyList<DvripCapability>> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
        {
            var response = await QuerySystemInfoRawAsync(DvripSysInfoType.Capabilities, cancellationToken).ConfigureAwait(false);
            return DvripDeviceProtocol.ParseCapabilities(response);
        }

        public async Task<string[]> GetChannelTitlesAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var request = DvripDeviceProtocol.BuildQueryChannelTitlesFrame();
            var response = await Transport.SendAndReceiveAsync(request, cancellationToken).ConfigureAwait(false);
            return DvripDeviceProtocol.ParseChannelTitlesResponse(response);
        }

        public async Task SetChannelTitlesAsync(
            IEnumerable<string> titles,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var request = DvripDeviceProtocol.BuildModifyChannelTitlesFrame(titles);
            await Transport.SendAndReceiveAsync(request, cancellationToken).ConfigureAwait(false);
        }

        public async Task<DateTime> GetTimeAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var request = DvripDeviceProtocol.BuildGetTimeFrame();
            var response = await Transport.SendAndReceiveAsync(request, cancellationToken).ConfigureAwait(false);
            return DvripDeviceProtocol.ParseGetTimeResponse(response);
        }

        public async Task SetTimeAsync(DateTime dateTime, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var request = DvripDeviceProtocol.BuildSetTimeFrame(dateTime);
            await Transport.SendAndReceiveAsync(request, cancellationToken).ConfigureAwait(false);
        }

        public async Task RebootAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var request = DvripDeviceProtocol.BuildControlDeviceFrame(DvripDeviceControlAction.Reboot);
            await Transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        public async Task ShutdownAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var request = DvripDeviceProtocol.BuildControlDeviceFrame(DvripDeviceControlAction.Shutdown);
            await Transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
