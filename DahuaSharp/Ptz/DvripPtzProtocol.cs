using System;
using DahuaSharp.Protocol;

namespace DahuaSharp.Ptz
{
    /// <summary>
    /// Standard Dahua DVR-IP PTZ control commands (opcode 0x12).
    /// </summary>
    public enum DvripPtzCommand : byte
    {
        Up = 0x00,
        Down = 0x01,
        Left = 0x02,
        Right = 0x03,
        ZoomTele = 0x04,
        ZoomWide = 0x05,
        FocusNear = 0x06,
        FocusFar = 0x07,
        IrisLarge = 0x08,
        IrisSmall = 0x09,
        GotoPreset = 0x10,
        SetPreset = 0x11,
        ClearPreset = 0x12,
        LeftUp = 0x20,
        RightUp = 0x21,
        LeftDown = 0x22,
        RightDown = 0x23,
        AddTour = 0x24,
        DeleteTour = 0x25,
        ClearTour = 0x26,
        StartTour = 0x27,
        StopTour = 0x28,
        MenuOpen = 0x39,
        MenuClose = 0x3a,
        MenuOk = 0x3b,
        MenuCancel = 0x3c,
        MenuUp = 0x3d,
        MenuDown = 0x3e,
        MenuLeft = 0x3f,
        MenuRight = 0x40
    }

    /// <summary>
    /// Packet builders for DVR-IP binary PTZ control (0x12 / PtzControlCompact_0x12).
    /// </summary>
    public static class DvripPtzProtocol
    {
        public static DvripFrame BuildPtzFrame(
            byte channel,
            DvripPtzCommand command,
            byte param1 = 0,
            byte param2 = 0,
            byte param3 = 0,
            bool stop = false)
        {
            var frame = new DvripFrame(DvripCommand.PtzControl);
            frame.SetHeaderByte(8, channel);
            frame.SetHeaderByte(9, (byte)command);
            frame.SetHeaderByte(10, param1);
            frame.SetHeaderByte(11, param2);
            frame.SetHeaderByte(12, param3);
            frame.SetHeaderByte(16, stop ? (byte)0x01 : (byte)0x00);
            return frame;
        }

        public static DvripFrame BuildMoveFrame(
            byte channel,
            DvripPtzCommand direction,
            byte speed = 4,
            bool stop = false)
        {
            if (speed < 1 || speed > 8)
            {
                throw new ArgumentOutOfRangeException(nameof(speed), "PTZ speed must be between 1 and 8.");
            }

            return BuildPtzFrame(channel, direction, param1: speed, param2: speed, param3: 0, stop: stop);
        }

        public static DvripFrame BuildPresetFrame(byte channel, DvripPtzCommand presetCommand, byte presetIndex)
        {
            if (presetCommand != DvripPtzCommand.GotoPreset &&
                presetCommand != DvripPtzCommand.SetPreset &&
                presetCommand != DvripPtzCommand.ClearPreset)
            {
                throw new ArgumentException("Command must be GotoPreset, SetPreset, or ClearPreset.", nameof(presetCommand));
            }

            if (presetIndex == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(presetIndex), "Preset index is 1-based.");
            }

            return BuildPtzFrame(channel, presetCommand, param1: 0, param2: presetIndex, param3: 0, stop: false);
        }
    }
}
