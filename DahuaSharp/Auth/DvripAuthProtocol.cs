using System;
using System.Collections.Generic;
using System.Text;
using DahuaSharp.Protocol;

namespace DahuaSharp.Auth
{
    /// <summary>
    /// Packet builders and parsers for DVR-IP authentication (0xa0/0xb0),
    /// keep-alive (0xa1/0xb1), and logout (0x0a).
    /// </summary>
    public static class DvripAuthProtocol
    {
        private static readonly byte[] LoginMagicFooter = { 0xa1, 0xaa };

        public static DvripFrame BuildLegacyLoginFrame(string username, string password, bool useOldDigest = false)
        {
            if (string.IsNullOrEmpty(username)) throw new ArgumentException("Username cannot be empty.", nameof(username));
            if (password == null) throw new ArgumentNullException(nameof(password));

            string effectivePassword = useOldDigest ? DahuaPasswordHasher.ComputeOldDigest(password) : password;

            var frame = new DvripFrame(DvripCommand.Login);
            frame.SetHeaderByte(1, 0x01);
            frame.SetHeaderByte(3, 0x60);
            frame.SetHeaderAsciiString(8, 8, username);
            frame.SetHeaderAsciiString(16, 8, effectivePassword);
            frame.SetHeaderByte(24, 0x05); // client protocol version
            frame.SetHeaderByte(25, useOldDigest ? (byte)0x02 : (byte)0x01);
            frame.SetHeaderBytes(30, LoginMagicFooter);
            return frame;
        }

        public static DvripFrame BuildExtendedLoginFrame(string username, string password, bool useOldDigest = false)
        {
            if (string.IsNullOrEmpty(username)) throw new ArgumentException("Username cannot be empty.", nameof(username));
            if (password == null) throw new ArgumentNullException(nameof(password));

            string effectivePassword = useOldDigest ? DahuaPasswordHasher.ComputeOldDigest(password) : password;
            byte[] extra = Encoding.UTF8.GetBytes($"{username}&&{effectivePassword}");

            var frame = new DvripFrame(DvripCommand.Login, extra);
            frame.SetHeaderByte(1, 0x01);
            frame.SetHeaderByte(3, 0x60);
            frame.SetHeaderByte(24, 0x05);
            frame.SetHeaderByte(25, useOldDigest ? (byte)0x02 : (byte)0x01);
            frame.SetHeaderByte(28, 0x01); // extended credentials in ExtraData
            frame.SetHeaderBytes(30, LoginMagicFooter);
            return frame;
        }

        public static DvripFrame BuildChallengeInitFrame(string username)
        {
            if (string.IsNullOrEmpty(username)) throw new ArgumentException("Username cannot be empty.", nameof(username));

            // Verified against dhnetsdk.dll (0x100861e5..0x10086384) and live Intelbras MHDX 1116 V4.000
            byte[] extra = Encoding.UTF8.GetBytes($"{username}&&");
            var frame = new DvripFrame(DvripCommand.Login, extra);
            frame.SetHeaderByte(1, 0x05);
            frame.SetHeaderByte(3, 0x60);
            frame.SetHeaderByte(24, 0x05);
            frame.SetHeaderByte(25, 0x02);
            frame.SetHeaderByte(27, 0x01);
            frame.SetHeaderByte(28, 0x01);
            frame.SetHeaderBytes(30, LoginMagicFooter);
            return frame;
        }

        public static DvripFrame BuildChallengeResponseFrame(
            string username,
            string password,
            string realm,
            string random,
            int? clientRandom = null)
        {
            if (string.IsNullOrEmpty(username)) throw new ArgumentException("Username cannot be empty.", nameof(username));
            if (password == null) throw new ArgumentNullException(nameof(password));
            if (string.IsNullOrEmpty(realm)) throw new ArgumentException("Realm cannot be empty.", nameof(realm));
            if (string.IsNullOrEmpty(random)) throw new ArgumentException("Random challenge cannot be empty.", nameof(random));

            // Verified against dhnetsdk.dll (0x100865dd header[27]=0x06, 0x1008662f NUL separator)
            // and live Intelbras MHDX 1116 V4.000 (uppercase double-MD5: "{user}&&{authHash}\0Random:{clientNonce}\r\n\r\n")
            string authHash = DahuaPasswordHasher.ComputeDvripChallengeResponse(username, realm, random, password);
            int clientNonce = clientRandom ?? System.Random.Shared.Next(100000, int.MaxValue);
            string payload = $"{username}&&{authHash}\0Random:{clientNonce}\r\n\r\n";

            var frame = new DvripFrame(DvripCommand.Login, Encoding.UTF8.GetBytes(payload));
            frame.SetHeaderByte(1, 0x05);
            frame.SetHeaderByte(3, 0x60);
            frame.SetHeaderByte(24, 0x05);
            frame.SetHeaderByte(25, 0x02);
            frame.SetHeaderByte(27, 0x06);
            frame.SetHeaderByte(28, 0x00);
            frame.SetHeaderBytes(30, LoginMagicFooter);
            return frame;
        }

        public static DvripLoginResult ParseLoginResponse(DvripFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Command != DvripCommand.LoginResponse)
            {
                throw new ProtocolException(
                    $"Expected LoginResponse (0xb0), but received 0x{frame.RawCommand:x2}.");
            }

            byte returnCode = frame.GetHeaderByte(8);
            byte detailCode = frame.GetHeaderByte(9);
            var metadata = ParseKeyValueMetadata(frame.GetExtraDataString(Encoding.UTF8));

            metadata.TryGetValue("Realm", out string realm);
            metadata.TryGetValue("Random", out string random);
            metadata.TryGetValue("Authorization", out string authorization);
            metadata.TryGetValue("Mac", out string macAddress);
            metadata.TryGetValue("DeviceClass", out string deviceClass);
            metadata.TryGetValue("DeviceType", out string deviceTypeName);

            int? lockLeft = TryGetInt(metadata, "LockLeftTime");
            int? leftTimes = TryGetInt(metadata, "leftTimes") ?? TryGetInt(metadata, "LeftTimes");
            if (!leftTimes.HasValue && returnCode != 0 && detailCode != (byte)DvripLoginErrorCode.ChallengeRequired)
            {
                byte hdrLeft = frame.GetHeaderByte(29);
                if (hdrLeft > 0 && !lockLeft.HasValue)
                {
                    leftTimes = hdrLeft;
                }
            }

            DvripLoginErrorCode errorCode;
            if (returnCode == 0)
            {
                errorCode = DvripLoginErrorCode.Success;
            }
            else if (lockLeft.HasValue)
            {
                errorCode = DvripLoginErrorCode.AccountLocked;
            }
            else
            {
                byte effectiveCode = detailCode != 0 ? detailCode : returnCode;
                errorCode = Enum.IsDefined(typeof(DvripLoginErrorCode), effectiveCode)
                    ? (DvripLoginErrorCode)effectiveCode
                    : DvripLoginErrorCode.Unknown;
            }

            return new DvripLoginResult
            {
                ReturnCode = returnCode,
                ErrorCode = errorCode,
                MultipleWindowsPreviewSupport = frame.GetHeaderByte(1),
                ChannelCount = frame.GetHeaderByte(10),
                Encoder = frame.GetHeaderByte(11),
                DeviceType = frame.GetHeaderByte(12),
                DeviceSubType = frame.GetHeaderByte(13),
                LoginId = frame.GetHeaderInt32(16),
                VideoType = frame.GetHeaderByte(28),
                Realm = realm,
                Random = random,
                Authorization = authorization,
                MacAddress = macAddress,
                DeviceClass = deviceClass,
                DeviceTypeName = deviceTypeName,
                LockLeftTimeSeconds = lockLeft,
                RemainingAttempts = leftTimes,
                Metadata = metadata
            };
        }

        public static DvripFrame BuildKeepAliveFrame(int loginId = 0)
        {
            var frame = new DvripFrame(DvripCommand.QueryWorkState);
            if (loginId != 0)
            {
                frame.SetHeaderInt32(24, loginId);
            }
            return frame;
        }

        public static DvripKeepAliveResult ParseKeepAliveResponse(DvripFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Command != DvripCommand.WorkStateResponse)
            {
                throw new ProtocolException(
                    $"Expected WorkStateResponse (0xb1), but received 0x{frame.RawCommand:x2}.");
            }

            return new DvripKeepAliveResult
            {
                StatusFlags = frame.GetHeaderByte(9),
                LoginId = frame.GetHeaderInt32(24),
                RawHeader = frame.GetHeaderBytes(0, DvripFrame.HeaderSize)
            };
        }

        public static DvripFrame BuildLogoutFrame(int loginId)
        {
            var frame = new DvripFrame(DvripCommand.Logout);
            frame.SetHeaderInt32(8, loginId);
            return frame;
        }

        internal static Dictionary<string, string> ParseKeyValueMetadata(string text)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(text)) return map;

            string[] lines = text.Split(new[] { "\r\n", "\n", "&&" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawLine in lines)
            {
                int sep = rawLine.IndexOf(':');
                if (sep <= 0) continue;

                string key = rawLine.Substring(0, sep).Trim();
                string val = rawLine.Substring(sep + 1).Trim();
                if (key.Length > 0)
                {
                    map[key] = val;
                }
            }

            return map;
        }

        private static int? TryGetInt(Dictionary<string, string> map, string key)
        {
            return map.TryGetValue(key, out string raw) && int.TryParse(raw, out int value)
                ? value
                : null;
        }
    }
}
