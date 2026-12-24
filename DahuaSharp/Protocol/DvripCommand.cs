namespace DahuaSharp.Protocol
{
    /// <summary>
    /// Known command opcodes for the Dahua/Intelbras DVR-IP binary protocol (TCP port 37777).
    /// </summary>
    public enum DvripCommand : byte
    {
        Logout = 0x0a,
        RealPlay = 0x11,
        PtzControl = 0x12,
        ShareComm = 0x20,
        LocalAlarmSet = 0x23,
        TimeManager = 0x24,
        ControlDevice = 0x60,
        AlarmNotify = 0x68,
        Login = 0xa0,
        QueryWorkState = 0xa1,
        QueryConfig = 0xa3,
        QuerySystemInfo = 0xa4,
        QueryRecord = 0xa5,
        QueryChannelTitles = 0xa8,
        LoginResponse = 0xb0,
        WorkStateResponse = 0xb1,
        QueryConfigResponse = 0xb3,
        SystemInfoResponse = 0xb4,
        QueryRecordResponse = 0xb5,
        ChannelTitlesResponse = 0xb8,
        MediaData = 0xbc,
        ModifyConfig = 0xc1,
        Playback = 0xc2,
        ModifyChannelTitle = 0xc6,
        SystemUpgrade = 0xc7,
        ConnectionRelationship = 0xf1,
        ExtendedCommand = 0xf4,
        F5Protocol = 0xf5,
        JsonRpc = 0xf6
    }
}
