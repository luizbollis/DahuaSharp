using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DahuaSharp.Protocol;

namespace DahuaSharp.Device
{
    /// <summary>
    /// Packet builders and parsers for DVR-IP device queries and control commands:
    /// 0xa4/0xb4 (QuerySysInfo), 0xa8/0xb8 (ChannelTitles), 0xc6 (ModifyChannelTitle),
    /// 0x24 (TimeManager), and 0x60 (ControlDevice).
    /// </summary>
    public static class DvripDeviceProtocol
    {
        public const int MaxChannelTitleBytes = 256;

        public static DvripFrame BuildQuerySystemInfoFrame(DvripSysInfoType infoType)
        {
            var frame = new DvripFrame(DvripCommand.QuerySystemInfo);
            frame.SetHeaderByte(8, (byte)infoType);
            return frame;
        }

        public static string ParseSystemInfoString(DvripFrame frame, DvripSysInfoType expectedType)
        {
            ValidateSystemInfoResponse(frame, expectedType);
            return frame.GetExtraDataString(Encoding.ASCII);
        }

        public static DvripVersionInfo ParseVersionInfo(DvripFrame frame)
        {
            ValidateSystemInfoResponse(frame, DvripSysInfoType.VersionInfo);

            byte[] data = frame.ExtraData;
            DateTime? buildDate = null;

            // Verified against real capture in Docs/Conversation (bytes 12..15 = uint16 year LE, byte month, byte day)
            if (data.Length >= 16)
            {
                int year = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12, 2));
                int month = data[14];
                int day = data[15];

                if (year >= 1990 && year <= 2100 && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
                {
                    buildDate = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified);
                }
            }

            return new DvripVersionInfo
            {
                BuildDate = buildDate,
                RawData = data
            };
        }

        public static IReadOnlyList<DvripCapability> ParseCapabilities(DvripFrame frame)
        {
            ValidateSystemInfoResponse(frame, DvripSysInfoType.Capabilities);

            string raw = frame.GetExtraDataString(Encoding.ASCII);
            var list = new List<DvripCapability>();
            if (string.IsNullOrWhiteSpace(raw)) return list;

            string[] entries = raw.Split(new[] { "&&" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string entry in entries)
            {
                string[] parts = entry.Split(':');
                string name = parts[0].Trim();
                if (name.Length == 0) continue;

                int version = parts.Length >= 2 && int.TryParse(parts[1].Trim(), out int parsedVer) ? parsedVer : 0;
                string[] features = parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2])
                    ? parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim()).ToArray()
                    : Array.Empty<string>();

                list.Add(new DvripCapability
                {
                    Name = name,
                    Version = version,
                    Features = features
                });
            }

            return list;
        }

        public static DvripFrame BuildQueryChannelTitlesFrame()
        {
            var frame = new DvripFrame(DvripCommand.QueryChannelTitles);
            frame.SetHeaderByte(8, 0x08);
            return frame;
        }

        public static string[] ParseChannelTitlesResponse(DvripFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Command != DvripCommand.ChannelTitlesResponse && frame.Command != DvripCommand.QueryChannelTitles)
            {
                throw new ProtocolException(
                    $"Expected ChannelTitles response (0xb8/0xa8), but received 0x{frame.RawCommand:x2}.");
            }

            string raw = frame.GetExtraDataString(Encoding.UTF8);
            if (string.IsNullOrEmpty(raw)) return Array.Empty<string>();

            return raw.Split(new[] { "&&" }, StringSplitOptions.RemoveEmptyEntries);
        }

        public static DvripFrame BuildModifyChannelTitlesFrame(IEnumerable<string> titles)
        {
            if (titles == null) throw new ArgumentNullException(nameof(titles));

            var titleList = titles.ToList();
            if (titleList.Count == 0)
            {
                throw new ArgumentException("At least one channel title must be provided.", nameof(titles));
            }

            foreach (string title in titleList)
            {
                if (title == null) throw new ArgumentException("Channel title cannot be null.", nameof(titles));
                int byteLen = Encoding.UTF8.GetByteCount(title);
                if (byteLen > MaxChannelTitleBytes)
                {
                    throw new ArgumentException(
                        $"Channel title '{title}' exceeds firmware limit of {MaxChannelTitleBytes} UTF-8 bytes ({byteLen} bytes).",
                        nameof(titles));
                }
            }

            string joined = string.Join("&&", titleList) + "&&";
            var frame = new DvripFrame(DvripCommand.ModifyChannelTitle, Encoding.UTF8.GetBytes(joined));
            frame.SetHeaderByte(8, 0x08);
            return frame;
        }

        public static DvripFrame BuildGetTimeFrame()
        {
            var frame = new DvripFrame(DvripCommand.TimeManager);
            frame.SetHeaderByte(8, 0x00); // get time
            return frame;
        }

        public static DvripFrame BuildSetTimeFrame(DateTime dateTime)
        {
            if (dateTime.Year < DahuaTimeCodec.BaseYear || dateTime.Year > DahuaTimeCodec.MaxYear)
            {
                throw new ArgumentOutOfRangeException(nameof(dateTime));
            }

            // Verified live on Intelbras MHDX 1116 V4.000: header[16..21] = [year-2000, month, day, hour, minute, second]
            var frame = new DvripFrame(DvripCommand.TimeManager);
            frame.SetHeaderByte(8, 0x01); // set time
            frame.SetHeaderByte(16, (byte)(dateTime.Year - DahuaTimeCodec.BaseYear));
            frame.SetHeaderByte(17, (byte)dateTime.Month);
            frame.SetHeaderByte(18, (byte)dateTime.Day);
            frame.SetHeaderByte(19, (byte)dateTime.Hour);
            frame.SetHeaderByte(20, (byte)dateTime.Minute);
            frame.SetHeaderByte(21, (byte)dateTime.Second);
            return frame;
        }

        public static DateTime ParseGetTimeResponse(DvripFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Command != DvripCommand.TimeManager && frame.RawCommand != 0x34)
            {
                throw new ProtocolException(
                    $"Expected TimeManager response (0x24/0x34), but received 0x{frame.RawCommand:x2}.");
            }

            // Primary format (verified live on Intelbras MHDX 1116 V4.000): 6 bytes [Y-2000, M, D, h, m, s] at [16..21]
            int y = DahuaTimeCodec.BaseYear + frame.GetHeaderByte(16);
            int mo = frame.GetHeaderByte(17);
            int d = frame.GetHeaderByte(18);
            int h = frame.GetHeaderByte(19);
            int mi = frame.GetHeaderByte(20);
            int s = frame.GetHeaderByte(21);

            if (mo >= 1 && mo <= 12 &&
                d >= 1 && d <= DateTime.DaysInMonth(y, mo) &&
                h <= 23 && mi <= 59 && s <= 59)
            {
                return new DateTime(y, mo, d, h, mi, s, DateTimeKind.Unspecified);
            }

            // Fallback: 32-bit packed DH_TIME at [16..19] (legacy DVRs)
            uint packed = frame.GetHeaderUInt32(16);
            return DahuaTimeCodec.Decode(packed);
        }

        public static DvripFrame BuildControlDeviceFrame(DvripDeviceControlAction action)
        {
            var frame = new DvripFrame(DvripCommand.ControlDevice);
            frame.SetHeaderByte(8, (byte)action);
            return frame;
        }

        private static void ValidateSystemInfoResponse(DvripFrame frame, DvripSysInfoType expectedType)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Command != DvripCommand.SystemInfoResponse)
            {
                throw new ProtocolException(
                    $"Expected SystemInfoResponse (0xb4), but received 0x{frame.RawCommand:x2}.");
            }

            byte actualType = frame.GetHeaderByte(8);
            if (actualType != (byte)expectedType)
            {
                throw new ProtocolException(
                    $"Expected SystemInfo subtype 0x{(byte)expectedType:x2} ({expectedType}), but received 0x{actualType:x2}.");
            }
        }
    }
}
