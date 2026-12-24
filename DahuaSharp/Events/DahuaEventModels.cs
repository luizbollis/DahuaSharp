using System;
using System.Collections.Generic;
using System.Text.Json;
using DahuaSharp.Protocol;

namespace DahuaSharp.Events
{
    /// <summary>
    /// Standard DVR-IP binary alarm notification categories (opcode 0x68 / DVRIP::CAlarmCenter).
    /// </summary>
    public enum DvripAlarmType : byte
    {
        Unknown = 0x00,
        ExternalAlarm = 0x01,
        VideoLoss = 0x02,
        VideoMotion = 0x03,
        VideoBlind = 0x04,
        DiskFull = 0x05,
        DiskError = 0x06,
        AudioMutation = 0x07
    }

    /// <summary>
    /// Parsed DVR-IP binary alarm notification (0x68).
    /// </summary>
    public sealed class DvripAlarmNotification
    {
        public DvripAlarmType AlarmType { get; init; }
        public byte RawAlarmType { get; init; }
        public uint ChannelMask { get; init; }
        public IReadOnlyList<int> ActiveChannels { get; init; } = Array.Empty<int>();
        public byte[] RawExtraData { get; init; } = Array.Empty<byte>();
    }

    /// <summary>
    /// Normalized event emitted by DHIP eventManager.attach (client.notifyEventStream).
    /// </summary>
    public sealed class DahuaEvent
    {
        public string Code { get; init; }
        public string Action { get; init; }
        public int Index { get; init; }
        public JsonElement? Data { get; init; }
    }

    /// <summary>
    /// Active DHIP eventManager subscription handle.
    /// </summary>
    public sealed class DhipEventSubscription
    {
        public uint ObjectId { get; init; }
        public uint SubscriptionId { get; init; }
        public IReadOnlyList<string> Codes { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// Packet helpers for DVR-IP binary alarm notifications (0x68).
    /// </summary>
    public static class DvripAlarmProtocol
    {
        public static DvripFrame BuildSubscribeAlarmsFrame(bool enable = true)
        {
            var frame = new DvripFrame(DvripCommand.AlarmNotify);
            frame.SetHeaderByte(8, enable ? (byte)0x01 : (byte)0x00);
            return frame;
        }

        public static DvripAlarmNotification ParseAlarmNotification(DvripFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Command != DvripCommand.AlarmNotify)
            {
                throw new ProtocolException($"Expected AlarmNotify (0x68), but received 0x{frame.RawCommand:x2}.");
            }

            byte rawType = frame.GetHeaderByte(8);
            uint channelMask = frame.GetHeaderUInt32(16);

            var channels = new List<int>();
            for (int ch = 0; ch < 32; ch++)
            {
                if ((channelMask & (1u << ch)) != 0)
                {
                    channels.Add(ch);
                }
            }

            var alarmType = Enum.IsDefined(typeof(DvripAlarmType), rawType)
                ? (DvripAlarmType)rawType
                : DvripAlarmType.Unknown;

            return new DvripAlarmNotification
            {
                AlarmType = alarmType,
                RawAlarmType = rawType,
                ChannelMask = channelMask,
                ActiveChannels = channels,
                RawExtraData = frame.ExtraData
            };
        }
    }
}
