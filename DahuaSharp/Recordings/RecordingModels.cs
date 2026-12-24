using System;
using System.Collections.Generic;

namespace DahuaSharp.Recordings
{
    public enum DvripRecordType : byte
    {
        All = 0x00,
        Alarm = 0x01,
        Motion = 0x02,
        Regular = 0x03
    }

    public enum DvripPlaybackMode : byte
    {
        PlaybackByTime = 0x00,
        DownloadByTime = 0x01,
        Stop = 0x02
    }

    /// <summary>
    /// Search criteria for querying recorded video/image segments on a Dahua/Intelbras DVR.
    /// </summary>
    public sealed class DahuaRecordQuery
    {
        public int Channel { get; set; }
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        public string VideoStream { get; set; } = "Main";
        public string[] Types { get; set; } = { "dav" };
        public string[] Flags { get; set; }
        public string[] Events { get; set; }
    }

    /// <summary>
    /// Metadata for a single recorded segment returned by DVR-IP (0xb5) or DHIP (mediaFileFind).
    /// </summary>
    public sealed class DahuaRecordingInfo
    {
        public int Channel { get; init; }
        public DateTime StartTime { get; init; }
        public DateTime EndTime { get; init; }
        public long LengthBytes { get; init; }
        public string FilePath { get; init; }
        public string FileType { get; init; }
        public string VideoStream { get; init; }
        public int DriveNo { get; init; }
        public int Cluster { get; init; }
        public int Partition { get; init; }
        public DvripRecordType RecordType { get; init; }
        public IReadOnlyList<string> Flags { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Events { get; init; } = Array.Empty<string>();
    }
}
