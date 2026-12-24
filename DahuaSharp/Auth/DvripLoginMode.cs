namespace DahuaSharp.Auth
{
    /// <summary>
    /// Authentication strategy for DVR-IP (port 37777) 0xa0 login requests.
    /// </summary>
    public enum DvripLoginMode
    {
        /// <summary>
        /// Automatically picks LegacyPlain/OldDigest or Extended (for credentials > 8 chars)
        /// and seamlessly completes 2-step challenge-response if the DVR returns Random/Realm.
        /// </summary>
        Auto = 0,

        /// <summary>
        /// Legacy 32-byte 0xa0 login with up to 8-byte ASCII username/password in the header.
        /// </summary>
        LegacyPlain = 1,

        /// <summary>
        /// 32-byte 0xa0 login using the 8-character Dahua OldDigest password hash.
        /// </summary>
        OldDigest = 2,

        /// <summary>
        /// Extended 0xa0 login carrying "username&amp;&amp;password" in ExtraData (supports > 8-char credentials).
        /// </summary>
        Extended = 3,

        /// <summary>
        /// Explicit 2-step challenge-response (0xa0 -> 0xb0 with Random/Realm -> 0xa0 with Authorization).
        /// </summary>
        ChallengeResponse = 4
    }

    /// <summary>
    /// Known return/error codes from DVR-IP 0xb0 login responses.
    /// </summary>
    public enum DvripLoginErrorCode : byte
    {
        Success = 0,
        InvalidPassword = 1,
        InvalidUsername = 2,
        Timeout = 3,
        AlreadyLoggedIn = 4,
        AccountLocked = 5,
        IpBlacklisted = 6,
        MaxConnectionsReached = 7,
        SubConnectionFailed = 8,
        MainConnectionFailed = 9,
        ConnectionLimitExceeded = 10,
        ChallengeRequired = 14,
        Unknown = 255
    }
}
