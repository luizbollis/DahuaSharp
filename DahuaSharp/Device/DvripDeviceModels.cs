using System;
using System.Collections.Generic;

namespace DahuaSharp.Device
{
    /// <summary>
    /// Subtype selectors for DVR-IP QuerySystemInfo (0xa4 / 0xb4).
    /// </summary>
    public enum DvripSysInfoType : byte
    {
        VersionInfo = 0x01,
        DiskInfo = 0x02,
        DeviceType = 0x04,
        SerialNumber = 0x07,
        SoftwareVersion = 0x08,
        Capabilities = 0x1a
    }

    /// <summary>
    /// Actions for DVR-IP ControlDevice (0x60).
    /// </summary>
    public enum DvripDeviceControlAction : byte
    {
        Reboot = 0x00,
        Shutdown = 0x01
    }

    /// <summary>
    /// Parsed hardware/build metadata from QuerySystemInfo subtype 0x01.
    /// </summary>
    public sealed class DvripVersionInfo
    {
        public DateTime? BuildDate { get; init; }
        public byte[] RawData { get; init; } = Array.Empty<byte>();
    }

    /// <summary>
    /// Parsed capability entry from QuerySystemInfo subtype 0x1a (e.g. "FTP:1:Record,Snap").
    /// </summary>
    public sealed class DvripCapability
    {
        public string Name { get; init; }
        public int Version { get; init; }
        public IReadOnlyList<string> Features { get; init; } = Array.Empty<string>();
    }
}
