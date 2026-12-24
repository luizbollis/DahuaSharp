using System;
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
        /// Builds the 0x11 RealPlay start/stop request for live DHAV streaming over TCP 37777.
        /// </summary>
        public static DvripFrame BuildRealPlayFrame(
            byte channel,
            bool start,
            DvripStreamType streamType = DvripStreamType.Main)
        {
            var frame = new DvripFrame(DvripCommand.RealPlay);
            frame.SetHeaderByte(8, channel);
            frame.SetHeaderByte(9, start ? (byte)0x00 : (byte)0x01);
            frame.SetHeaderByte(10, (byte)streamType);
            frame.SetHeaderByte(12, 0x01);
            return frame;
        }
    }
}
