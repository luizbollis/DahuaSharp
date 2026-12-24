using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using DahuaSharp.Protocol;

namespace DahuaSharp.Recordings
{
    /// <summary>
    /// Packet builders and parsers for DVR-IP binary record search (0xa5/0xb5)
    /// and playback/download control (0xc2).
    /// </summary>
    public static class DvripRecordProtocol
    {
        public const int BinaryRecordEntrySize = 32;

        public static DvripFrame BuildQueryRecordsFrame(
            byte channel,
            DateTime startTime,
            DateTime endTime,
            DvripRecordType recordType = DvripRecordType.All)
        {
            if (endTime < startTime)
            {
                throw new ArgumentException("EndTime must be greater than or equal to StartTime.", nameof(endTime));
            }

            var frame = new DvripFrame(DvripCommand.QueryRecord);
            frame.SetHeaderByte(8, channel);
            frame.SetHeaderByte(9, (byte)recordType);
            frame.SetHeaderUInt32(16, DahuaTimeCodec.Encode(startTime));
            frame.SetHeaderUInt32(20, DahuaTimeCodec.Encode(endTime));
            return frame;
        }

        /// <summary>
        /// Encodes a 32-byte binary DVR-IP record entry (layout: [0]=channel, [1]=recordType,
        /// [2]=driveNo, [3]=partition, [4..7]=lengthBytes LE, [8..11]=startTime DH_TIME LE,
        /// [12..15]=endTime DH_TIME LE, [16..19]=cluster LE).
        /// </summary>
        public static byte[] EncodeBinaryRecordEntry(DahuaRecordingInfo info)
        {
            if (info == null) throw new ArgumentNullException(nameof(info));

            var entry = new byte[BinaryRecordEntrySize];
            entry[0] = (byte)info.Channel;
            entry[1] = (byte)info.RecordType;
            entry[2] = (byte)info.DriveNo;
            entry[3] = (byte)info.Partition;
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4, 4), (uint)Math.Max(0, info.LengthBytes));
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(8, 4), DahuaTimeCodec.Encode(info.StartTime));
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(12, 4), DahuaTimeCodec.Encode(info.EndTime));
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(16, 4), info.Cluster);
            return entry;
        }

        public static IReadOnlyList<DahuaRecordingInfo> ParseQueryRecordsResponse(DvripFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Command != DvripCommand.QueryRecordResponse && frame.RawCommand != 0xb6)
            {
                throw new ProtocolException(
                    $"Expected QueryRecordResponse (0xb5/0xb6), but received 0x{frame.RawCommand:x2}.");
            }

            byte[] data = frame.ExtraData;
            int count = data.Length / BinaryRecordEntrySize;
            var results = new List<DahuaRecordingInfo>(count);

            for (int i = 0; i < count; i++)
            {
                var span = data.AsSpan(i * BinaryRecordEntrySize, BinaryRecordEntrySize);
                int channel = span[0];
                byte rawType = span[1];
                int driveNo = span[2];
                int partition = span[3];
                uint length = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4));
                uint rawStart = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(8, 4));
                uint rawEnd = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(12, 4));
                int cluster = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(16, 4));

                if (!DahuaTimeCodec.TryDecode(rawStart, out DateTime start) ||
                    !DahuaTimeCodec.TryDecode(rawEnd, out DateTime end))
                {
                    continue;
                }

                var recordType = Enum.IsDefined(typeof(DvripRecordType), rawType)
                    ? (DvripRecordType)rawType
                    : DvripRecordType.All;

                results.Add(new DahuaRecordingInfo
                {
                    Channel = channel,
                    RecordType = recordType,
                    DriveNo = driveNo,
                    Partition = partition,
                    LengthBytes = length,
                    StartTime = start,
                    EndTime = end,
                    Cluster = cluster,
                    FileType = "dav"
                });
            }

            return results;
        }

        public static DvripFrame BuildPlaybackByTimeFrame(
            byte channel,
            DateTime startTime,
            DateTime endTime,
            DvripPlaybackMode mode = DvripPlaybackMode.PlaybackByTime)
        {
            if (mode != DvripPlaybackMode.Stop && endTime < startTime)
            {
                throw new ArgumentException("EndTime must be greater than or equal to StartTime.", nameof(endTime));
            }

            var frame = new DvripFrame(DvripCommand.Playback);
            frame.SetHeaderByte(8, channel);
            frame.SetHeaderByte(9, (byte)mode);
            if (mode != DvripPlaybackMode.Stop)
            {
                frame.SetHeaderUInt32(16, DahuaTimeCodec.Encode(startTime));
                frame.SetHeaderUInt32(20, DahuaTimeCodec.Encode(endTime));
            }
            return frame;
        }
    }
}
