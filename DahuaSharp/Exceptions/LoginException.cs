using System;
using DahuaSharp.Auth;

namespace DahuaSharp
{
    public class LoginException : Exception
    {
        public int ReturnCode { get; }
        public DvripLoginErrorCode ErrorCode { get; }
        public int? RemainingAttempts { get; }
        public int? LockLeftTimeSeconds { get; }

        public LoginException(int returnCode) : base(FormatMessage(returnCode, DvripLoginErrorCode.Unknown, null, null))
        {
            ReturnCode = returnCode;
            ErrorCode = Enum.IsDefined(typeof(DvripLoginErrorCode), (byte)returnCode)
                ? (DvripLoginErrorCode)returnCode
                : DvripLoginErrorCode.Unknown;
        }

        public LoginException(DvripLoginResult result)
            : base(FormatMessage(
                result?.ReturnCode ?? -1,
                result?.ErrorCode ?? DvripLoginErrorCode.Unknown,
                result?.RemainingAttempts,
                result?.LockLeftTimeSeconds))
        {
            ReturnCode = result?.ReturnCode ?? -1;
            ErrorCode = result?.ErrorCode ?? DvripLoginErrorCode.Unknown;
            RemainingAttempts = result?.RemainingAttempts;
            LockLeftTimeSeconds = result?.LockLeftTimeSeconds;
        }

        private static string FormatMessage(
            int returnCode,
            DvripLoginErrorCode errorCode,
            int? remainingAttempts,
            int? lockLeftTimeSeconds)
        {
            string msg = errorCode != DvripLoginErrorCode.Unknown && errorCode != DvripLoginErrorCode.Success
                ? $"Failed to login ({errorCode}, return code {returnCode})."
                : $"Failed to login, the return code is {returnCode}";

            if (remainingAttempts.HasValue)
            {
                msg += $" Remaining attempts: {remainingAttempts.Value}.";
            }

            if (lockLeftTimeSeconds.HasValue)
            {
                msg += $" Account locked for {lockLeftTimeSeconds.Value}s.";
            }

            return msg;
        }
    }
}
