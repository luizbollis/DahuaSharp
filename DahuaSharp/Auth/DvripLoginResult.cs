using System;
using System.Collections.Generic;

namespace DahuaSharp.Auth
{
    /// <summary>
    /// Parsed representation of a DVR-IP 0xb0 login response packet.
    /// </summary>
    public sealed class DvripLoginResult
    {
        public byte ReturnCode { get; init; }
        public DvripLoginErrorCode ErrorCode { get; init; }
        public bool IsSuccess => ReturnCode == 0 && !RequiresChallenge;
        public bool RequiresChallenge => !string.IsNullOrEmpty(Random) && !string.IsNullOrEmpty(Realm);

        public int LoginId { get; init; }
        public byte ChannelCount { get; init; }
        public byte Encoder { get; init; }
        public byte DeviceType { get; init; }
        public byte DeviceSubType { get; init; }
        public byte VideoType { get; init; }
        public byte MultipleWindowsPreviewSupport { get; init; }

        // Optional key:value metadata parsed from ExtraData (modern V4.x firmwares)
        public string Realm { get; init; }
        public string Random { get; init; }
        public string Authorization { get; init; }
        public string MacAddress { get; init; }
        public string DeviceClass { get; init; }
        public string DeviceTypeName { get; init; }
        public int? LockLeftTimeSeconds { get; init; }
        public int? RemainingAttempts { get; init; }
        public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parsed representation of a DVR-IP 0xb1 keep-alive / work-state response.
    /// </summary>
    public sealed class DvripKeepAliveResult
    {
        public int LoginId { get; init; }
        public byte StatusFlags { get; init; }
        public byte[] RawHeader { get; init; }
    }
}
