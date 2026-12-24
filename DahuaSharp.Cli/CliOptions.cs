using System;
using System.Collections.Generic;
using System.Globalization;
using DahuaSharp.Auth;
using DahuaSharp.Ptz;
using DahuaSharp.Streaming;

namespace DahuaSharp.Cli
{
    public sealed class CliOptions
    {
        public string Command { get; init; }
        public string Host { get; init; }
        public int Port { get; init; } = 37777;
        public string User { get; init; } = "admin";
        public string Password { get; init; } = string.Empty;
        public DvripLoginMode LoginMode { get; init; } = DvripLoginMode.Auto;
        public bool UseDhip { get; init; }
        public byte Channel { get; init; }
        public DvripStreamType StreamType { get; init; } = DvripStreamType.Main;
        public string InputPath { get; init; }
        public string OutputPath { get; init; }
        public string DavOutputPath { get; init; }
        public string AudioOutputPath { get; init; }
        public bool WaitForKeyFrame { get; init; } = true;
        public int? DurationSeconds { get; init; }
        public DvripPtzCommand PtzCommand { get; init; } = DvripPtzCommand.Up;
        public byte PtzSpeed { get; init; } = 4;
        public byte PresetIndex { get; init; } = 1;
        public int PtzDurationMs { get; init; } = 500;
        public string[] EventCodes { get; init; } = { "All" };
        public string[] SetTitles { get; init; }
        public DateTime? From { get; init; }
        public DateTime? To { get; init; }
        public bool ShowHelp { get; init; }

        public static CliOptions Parse(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return new CliOptions { ShowHelp = true };
            }

            string command = args[0].Trim().ToLowerInvariant();
            if (command == "-h" || command == "--help" || command == "help")
            {
                return new CliOptions { ShowHelp = true };
            }

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (!arg.StartsWith("-")) continue;

                string key = arg.TrimStart('-');
                if (i + 1 < args.Length && !args[i + 1].StartsWith("-"))
                {
                    map[key] = args[++i];
                }
                else
                {
                    flags.Add(key);
                }
            }

            if (flags.Contains("h") || flags.Contains("help"))
            {
                return new CliOptions { Command = command, ShowHelp = true };
            }

            map.TryGetValue("host", out string host);
            if (string.IsNullOrEmpty(host)) map.TryGetValue("h", out host);

            int port = GetInt(map, "port", 37777);
            string user = GetString(map, "user", GetString(map, "u", "admin"));
            string pass = GetString(map, "pass", GetString(map, "p", string.Empty));
            byte channel = (byte)GetInt(map, "channel", GetInt(map, "c", 0));

            var loginMode = DvripLoginMode.Auto;
            if (map.TryGetValue("login-mode", out string lmStr) &&
                Enum.TryParse(lmStr, ignoreCase: true, out DvripLoginMode parsedMode))
            {
                loginMode = parsedMode;
            }

            var streamType = DvripStreamType.Main;
            if (map.TryGetValue("substream", out string stStr))
            {
                if (int.TryParse(stStr, out int stInt) && Enum.IsDefined(typeof(DvripStreamType), (byte)stInt))
                {
                    streamType = (DvripStreamType)(byte)stInt;
                }
                else if (Enum.TryParse(stStr, ignoreCase: true, out DvripStreamType parsedSt))
                {
                    streamType = parsedSt;
                }
            }

            var ptzCmd = DvripPtzCommand.Up;
            if (map.TryGetValue("cmd", out string cmdStr) &&
                Enum.TryParse(cmdStr, ignoreCase: true, out DvripPtzCommand parsedPtz))
            {
                ptzCmd = parsedPtz;
            }

            int? seconds = map.TryGetValue("seconds", out string secStr) && int.TryParse(secStr, out int s) ? s : null;
            DateTime? from = TryParseDate(map, "from");
            DateTime? to = TryParseDate(map, "to");

            string[] eventCodes = map.TryGetValue("codes", out string codesStr)
                ? codesStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : new[] { "All" };

            string[] setTitles = map.TryGetValue("set", out string setStr)
                ? setStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : null;

            return new CliOptions
            {
                Command = command,
                Host = host,
                Port = port,
                User = user,
                Password = pass,
                LoginMode = loginMode,
                UseDhip = flags.Contains("dhip"),
                Channel = channel,
                StreamType = streamType,
                InputPath = GetString(map, "in", null),
                OutputPath = GetString(map, "out", GetString(map, "o", null)),
                DavOutputPath = GetString(map, "dav", null),
                AudioOutputPath = GetString(map, "audio", null),
                WaitForKeyFrame = !flags.Contains("no-wait-keyframe"),
                DurationSeconds = seconds,
                PtzCommand = ptzCmd,
                PtzSpeed = (byte)GetInt(map, "speed", 4),
                PresetIndex = (byte)GetInt(map, "preset", 1),
                PtzDurationMs = GetInt(map, "duration-ms", 500),
                EventCodes = eventCodes,
                SetTitles = setTitles,
                From = from,
                To = to
            };
        }

        private static string GetString(Dictionary<string, string> map, string key, string fallback) =>
            map.TryGetValue(key, out string val) ? val : fallback;

        private static int GetInt(Dictionary<string, string> map, string key, int fallback) =>
            map.TryGetValue(key, out string raw) && int.TryParse(raw, out int val) ? val : fallback;

        private static DateTime? TryParseDate(Dictionary<string, string> map, string key)
        {
            if (!map.TryGetValue(key, out string raw)) return null;
            if (DateTime.TryParseExact(raw, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ||
                DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            {
                return dt;
            }
            throw new ArgumentException($"Invalid date/time for --{key}: '{raw}'. Expected 'yyyy-MM-dd HH:mm:ss'.");
        }
    }
}
