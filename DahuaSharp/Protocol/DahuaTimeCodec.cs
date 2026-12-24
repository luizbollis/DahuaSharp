using System;

namespace DahuaSharp.Protocol
{
    /// <summary>
    /// Encodes and decodes the 32-bit Dahua packed timestamp format (DH_TIME)
    /// used across DVR-IP time management (0x24), record search (0xa5), and DHAV frame headers.
    /// Bit layout (LSB to MSB):
    ///   bits  0..5  (6 bits): Second (0..59)
    ///   bits  6..11 (6 bits): Minute (0..59)
    ///   bits 12..16 (5 bits): Hour   (0..23)
    ///   bits 17..21 (5 bits): Day    (1..31)
    ///   bits 22..25 (4 bits): Month  (1..12)
    ///   bits 26..31 (6 bits): Year - 2000 (0..63 => 2000..2063)
    /// </summary>
    public static class DahuaTimeCodec
    {
        public const int BaseYear = 2000;
        public const int MaxYear = 2063;

        public static uint Encode(DateTime dateTime)
        {
            if (dateTime.Year < BaseYear || dateTime.Year > MaxYear)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(dateTime),
                    $"Dahua 32-bit timestamps support years {BaseYear}..{MaxYear} (got {dateTime.Year}).");
            }

            uint yearOffset = (uint)(dateTime.Year - BaseYear);
            return ((yearOffset & 0x3Fu) << 26)
                 | (((uint)dateTime.Month & 0x0Fu) << 22)
                 | (((uint)dateTime.Day & 0x1Fu) << 17)
                 | (((uint)dateTime.Hour & 0x1Fu) << 12)
                 | (((uint)dateTime.Minute & 0x3Fu) << 6)
                 | ((uint)dateTime.Second & 0x3Fu);
        }

        public static DateTime Decode(uint packed)
        {
            if (!TryDecode(packed, out DateTime result))
            {
                throw new ProtocolException($"Invalid Dahua packed timestamp: 0x{packed:X8}.");
            }
            return result;
        }

        public static bool TryDecode(uint packed, out DateTime dateTime)
        {
            int second = (int)(packed & 0x3Fu);
            int minute = (int)((packed >> 6) & 0x3Fu);
            int hour = (int)((packed >> 12) & 0x1Fu);
            int day = (int)((packed >> 17) & 0x1Fu);
            int month = (int)((packed >> 22) & 0x0Fu);
            int year = BaseYear + (int)((packed >> 26) & 0x3Fu);

            if (month < 1 || month > 12 ||
                day < 1 || day > DateTime.DaysInMonth(year, month) ||
                hour > 23 || minute > 59 || second > 59)
            {
                dateTime = default;
                return false;
            }

            dateTime = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
            return true;
        }
    }
}
