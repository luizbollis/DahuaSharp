using System;
using System.Text;
using DahuaSharp.Protocol;

namespace DahuaSharp.Streaming
{
    public enum DvripStreamType : byte
    {
        Main = 0,
        SubStream1 = 1,
        SubStream2 = 2
    }

    public enum DvripSubConnectionType : byte
    {
        RealPlay = 0x01,
        Playback = 0x02,
        Download = 0x03,
        Talk = 0x04
    }

    /// <summary>
    /// Packet builders for DVR-IP media operations:
    /// 0xf1 (ConnectionRelationship), 0x11 (RealPlay / Snapshot capture).
    /// </summary>
    public static class DvripMediaProtocol
    {
        /// <summary>
        /// Builds the 0x11 + 40-byte ExtraData snapshot capture request (byte-compatible with CaptureRequest).
        /// </summary>
        public static DvripFrame BuildSnapshotRequestFrame(byte channel = 0)
        {
            var extra = new byte[40];
            extra[0] = channel;
            extra[20] = 0x01;
            extra[24] = 0x01;

            var frame = new DvripFrame(DvripCommand.RealPlay, extra);
            frame.SetHeaderByte(28, 0x0a);
            return frame;
        }

        /// <summary>
        /// Builds the 0xf1 ConnectionRelationship request sent on a secondary TCP connection
        /// to bind it to an existing authenticated LoginId.
        /// </summary>
        public static DvripFrame BuildSubConnectionFrame(
            int loginId,
            DvripSubConnectionType connectionType,
            byte channel,
            DvripStreamType streamType = DvripStreamType.Main)
        {
            var frame = new DvripFrame(DvripCommand.ConnectionRelationship);
            frame.SetHeaderInt32(8, loginId);
            frame.SetHeaderByte(12, (byte)connectionType);
            frame.SetHeaderByte(13, (byte)(channel + 1)); // 1-based channel on 0xf1
            frame.SetHeaderByte(14, (byte)streamType);
            return frame;
        }

        /// <summary>
        /// Builds the 0x11 RealPlay start/stop request sent on the control connection for live DHAV streaming
        /// (verified against dhnetsdk.dll 0x1009af6c and live Intelbras MHDX 1116 V4.000).
        /// Header[3]=0x01, Header[8+channel]=0x01 (start) / 0x00 (stop), ExtraData[16] carries per-channel streamType.
        /// </summary>
        public static DvripFrame BuildRealPlayFrame(
            byte channel,
            bool start,
            DvripStreamType streamType = DvripStreamType.Main)
        {
            if (channel >= 16)
            {
                // Channels >= 16 use ASCII ExtraData with header[26]=0x08
                // (verified against dhnetsdk.dll 0x1009add3 and live 32-channel Intelbras NVD 3332 V4.001)
                string payload =
                    $"ChannelName:{channel}\r\nStream:{(byte)streamType}\r\nOperate:{(start ? 1 : 0)}\r\nProtocol:tcp\r\n\r\n";
                var frameLarge = new DvripFrame(DvripCommand.RealPlay, Encoding.ASCII.GetBytes(payload));
                frameLarge.SetHeaderByte(3, 0x01);
                frameLarge.SetHeaderByte(26, 0x08);
                return frameLarge;
            }

            byte[] extra = streamType == DvripStreamType.Main ? Array.Empty<byte>() : new byte[16];
            if (extra.Length > 0)
            {
                extra[channel] = (byte)streamType;
            }

            var frame = new DvripFrame(DvripCommand.RealPlay, extra);
            frame.SetHeaderByte(3, 0x01);
            frame.SetHeaderByte(8 + channel, start ? (byte)0x01 : (byte)0x00);
            return frame;
        }
    }
}
