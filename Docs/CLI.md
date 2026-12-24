# DahuaSharp.Cli — Command-Line Reference

`DahuaSharp.Cli` is a TaniDVR-inspired CLI utility for inspecting, capturing, streaming, controlling, and demuxing Dahua/Intelbras DVRs over port `37777`.

```bash
dotnet run --project DahuaSharp.Cli -- <command> [options]
```

---

## Common Connection Options

| Option | Alias | Default | Description |
|---|---|---|---|
| `--host <ip>` | `-h` | *(required)* | DVR IP address or hostname |
| `--port <n>` | — | `37777` | DVR-IP / DHIP TCP port |
| `--user <name>` | `-u` | `admin` | Username |
| `--pass <pwd>` | `-p` | `""` | Password |
| `--login-mode <mode>` | — | `Auto` | `Auto`, `ChallengeResponse`, `Extended`, `OldDigest`, `LegacyPlain` |
| `--dhip` | — | `false` | Use standalone DHIP (`0x20`) transport instead of DVR-IP (`0xa0`) where supported |
| `--channel <n>` | `-c` | `0` | 0-based channel index (`0` = Channel 1) |
| `--seconds <n>` | — | *(unlimited)* | Auto-stop streaming / event monitoring after `N` seconds |

---

## Commands

### 1. `info` — Device Information & Clock
Queries login metadata (`LoginId`, channel count, MAC), device model (`0xf6`), serial, software version, build date, DVR clock (`0x24`), and capabilities (`0xa4`).

```bash
dotnet run --project DahuaSharp.Cli -- info --host 192.168.13.37 --user admin --pass admin
```

### 2. `channels` — Read or Rename Channel Titles
Lists all configured channel names (`0xa8`), or updates them with `--set` (`0xc6`).

```bash
# List channels
dotnet run --project DahuaSharp.Cli -- channels --host 192.168.13.37 --user admin --pass admin

# Rename channels (comma-separated)
dotnet run --project DahuaSharp.Cli -- channels --host 192.168.13.37 --user admin --pass admin --set "CAM 1,Entrance,Garage"
```

### 3. `snapshot` — Capture JPEG Snapshot
Captures a single JPEG frame over port `37777` (`0x11` → `0xbc`).

```bash
dotnet run --project DahuaSharp.Cli -- snapshot --host 192.168.13.37 --user admin --pass admin --channel 0 --out ch0.jpg
```

### 4. `stream` — Live DHAV Capture & Real-Time Demuxing
Opens a live stream (`0xf1` + `0x11` → `0xbc`) and writes demuxed elementary video (`--out`), raw audio (`--audio`), and/or raw DHAV container (`--dav`).

| Option | Default | Description |
|---|---|---|
| `--substream <0\|1\|2\|Main\|SubStream1\|SubStream2>` | `Main` | Stream profile (`0`=Main, `1`=SubStream1, `2`=SubStream2) |
| `--out <file.h264>` / `-o` | — | Output elementary video file (H.264 / H.265 Annex-B) |
| `--audio <file.raw>` | — | Output raw audio elementary stream |
| `--dav <file.dav>` | — | Output raw DHAV container |
| `--no-wait-keyframe` | `false` | Write leading P-frames before the first I-frame |
| `--seconds <n>` | — | Stop after `N` seconds (`Ctrl+C` also stops cleanly) |

```bash
dotnet run --project DahuaSharp.Cli -- stream \
  --host 192.168.13.37 --user admin --pass admin \
  --channel 0 --substream SubStream1 --seconds 10 \
  --out ch0.h264 --dav ch0.dav
```

Remux captured H.264 or `.dav` to MP4 with FFmpeg:
```bash
ffmpeg -i ch0.dav -c copy ch0.mp4
```

### 5. `ptz` — Binary PTZ Control (`0x12`)

| Option | Default | Description |
|---|---|---|
| `--cmd <cmd>` | `Up` | `Up`, `Down`, `Left`, `Right`, `ZoomIn`, `ZoomOut`, `FocusNear`, `FocusFar`, `IrisOpen`, `IrisClose`, `PresetGoto`, `PresetSet`, `PresetClear` |
| `--speed <1..8>` | `4` | Movement speed |
| `--duration-ms <ms>` | `500` | Movement duration before sending stop command |
| `--preset <n>` | `1` | Preset number (for preset commands) |

```bash
dotnet run --project DahuaSharp.Cli -- ptz --host 192.168.13.37 --user admin --pass admin --channel 0 --cmd Right --speed 4 --duration-ms 500
dotnet run --project DahuaSharp.Cli -- ptz --host 192.168.13.37 --user admin --pass admin --channel 0 --cmd PresetGoto --preset 1
```

### 6. `events` — Real-Time Event Subscription (DHIP)
Subscribes to real-time events via `eventManager.attach` (`--codes` comma-separated, default `All`).

```bash
dotnet run --project DahuaSharp.Cli -- events --host 192.168.13.37 --user admin --pass admin --codes VideoMotion,VideoLoss --seconds 30
```

### 7. `records` — Search Recordings
Queries recordings for a channel and date/time window (`yyyy-MM-dd HH:mm:ss`, default: today until now) using `0xf6` `mediaFileFind.*` (or standalone DHIP with `--dhip`).

```bash
dotnet run --project DahuaSharp.Cli -- records \
  --host 192.168.13.37 --user admin --pass admin \
  --channel 0 --from "2026-12-24 00:00:00" --to "2026-12-24 23:59:59"
```

### 8. `download` — Download Recording Range (`0xc2`)
Downloads a time range into a `.dav` file.

```bash
dotnet run --project DahuaSharp.Cli -- download \
  --host 192.168.13.37 --user admin --pass admin \
  --channel 0 --from "2026-12-24 10:00:00" --to "2026-12-24 10:02:00" \
  --out clip.dav
```

### 9. `demux` — Offline `.dav` Demuxer
Extracts elementary video and audio streams from any local `.dav` file without connecting to a DVR.

```bash
dotnet run --project DahuaSharp.Cli -- demux --in clip.dav --out clip.h264 --audio clip.raw
```

---

## Exit Codes

| Code | Meaning |
|---:|---|
| `0` | Success (or cleanly cancelled via `--seconds` / `Ctrl+C`) |
| `1` | Runtime, network, authentication, or protocol error |
| `2` | Invalid or missing CLI arguments |
