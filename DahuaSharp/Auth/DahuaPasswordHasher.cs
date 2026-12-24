using System;
using System.Security.Cryptography;
using System.Text;

namespace DahuaSharp.Auth
{
    /// <summary>
    /// Password hashing algorithms used by Dahua and Intelbras DVRs
    /// (verified against firmware V4.000 web/app/jsCore/Common.js and md5.js).
    /// </summary>
    public static class DahuaPasswordHasher
    {
        /// <summary>
        /// Computes the legacy 8-character Dahua "OldDigest" hash used by DVR-IP (0xa0)
        /// and older HTTP/RPC2 logins. Example: "admin" -> "6QNMIQGe".
        /// </summary>
        public static string ComputeOldDigest(string password)
        {
            if (password == null) throw new ArgumentNullException(nameof(password));

            byte[] md5 = MD5.HashData(Encoding.UTF8.GetBytes(password));
            char[] output = new char[8];

            for (int k = 0; k < 8; k++)
            {
                int v = (md5[2 * k] + md5[2 * k + 1]) % 62;
                int ascii = v <= 9
                    ? v + 48      // '0'..'9'
                    : v <= 35
                        ? v + 55  // 'A'..'Z'
                        : v + 61; // 'a'..'z'
                output[k] = (char)ascii;
            }

            return new string(output);
        }

        /// <summary>
        /// Computes uppercase hexadecimal MD5 (matching Dahua firmware web/RPC2/DHIP hex_md5).
        /// </summary>
        public static string ComputeMd5UpperHex(string input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes(input));
            return Convert.ToHexString(hash);
        }

        /// <summary>
        /// Computes lowercase hexadecimal MD5 (matching dhnetsdk.dll binary 0xa0 port 37777 login).
        /// </summary>
        public static string ComputeMd5LowerHex(string input)
        {
            return ComputeMd5UpperHex(input).ToLowerInvariant();
        }

        /// <summary>
        /// Computes the HA1 component for Dahua "Default" digest authentication (uppercase, RPC2/DHIP):
        /// MD5_UPPER("{username}:{realm}:{password}").
        /// </summary>
        public static string ComputeDefaultHa1(string username, string realm, string password)
        {
            if (username == null) throw new ArgumentNullException(nameof(username));
            if (realm == null) throw new ArgumentNullException(nameof(realm));
            if (password == null) throw new ArgumentNullException(nameof(password));

            return ComputeMd5UpperHex($"{username}:{realm}:{password}");
        }

        /// <summary>
        /// Computes the final response for Dahua "Default" 2-step authentication (uppercase, RPC2/DHIP):
        /// MD5_UPPER("{username}:{random}:{HA1_UPPER}").
        /// </summary>
        public static string ComputeDefaultResponse(string username, string realm, string random, string password)
        {
            if (random == null) throw new ArgumentNullException(nameof(random));

            string ha1 = ComputeDefaultHa1(username, realm, password);
            return ComputeMd5UpperHex($"{username}:{random}:{ha1}");
        }

        /// <summary>
        /// Computes the lowercase double-MD5 response used by binary DVR-IP 0xa0 V4.x challenge-response
        /// (verified against dhnetsdk.dll and Intelbras MHDX 1116 V4.000):
        /// MD5_LOWER("{username}:{random}:{MD5_LOWER("{username}:{realm}:{password}")}").
        /// </summary>
        public static string ComputeDvripChallengeResponse(string username, string realm, string random, string password)
        {
            if (username == null) throw new ArgumentNullException(nameof(username));
            if (realm == null) throw new ArgumentNullException(nameof(realm));
            if (random == null) throw new ArgumentNullException(nameof(random));
            if (password == null) throw new ArgumentNullException(nameof(password));

            string ha1 = ComputeMd5LowerHex($"{username}:{realm}:{password}");
            return ComputeMd5LowerHex($"{username}:{random}:{ha1}");
        }
    }
}
