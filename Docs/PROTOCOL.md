# DahuaSharp — Wire Protocol Specification

Technical reference for the binary DVR-IP, DHIP, and DHAV protocols implemented in `DahuaSharp` over TCP port `37777` (verified against Dahua/Intelbras V4.000 firmware captures and live devices).

---

## 1. DVR-IP Framing (`DvripFrame`)

Every DVR-IP message on TCP port `37777` consists of a **fixed 32-byte little-endian header** followed by `ExtraDataLength` bytes of payload:

| Byte Offset | Size | Type | Description |
|---|---:|---|---|
| `0` | 1 | `byte` | Command opcode (`DvripCommand`) |
| `1..3` | 3 | `byte[3]` | Command-specific flags / sub-command |
| `4..7` | 4 | `int32 LE` | `ExtraDataLength` (`N` bytes following header) |
| `8..31` | 24 | `byte[24]` | Command-specific inline parameters |
| `32..32+N-1` | `N` | `byte[N]` | `ExtraData` payload |

### Core Opcodes (`DvripCommand`)

| Opcode | Name | Direction | Purpose |
|---:|---|---|---|
| `0x0a` | `Logout` | C → D | Terminate authenticated DVR-IP session |
| `0x11` | `RealPlay` | C → D | Start/stop live video stream (`hdr[3]=0x01`) or capture snapshot (`hdr[28]=0x0a`) |
| `0x12` | `PtzControl` | C → D | PTZ movement, zoom/focus/iris, presets |
| `0x24` | `TimeConfig` | C ↔ D | Get (`hdr[16..21]=0`) / Set DVR clock |
| `0x60` | `ControlDevice` | C → D | Reboot / shutdown device |
| `0x68` | `AlarmSubscribe` / `Notify` | C ↔ D | Subscribe to and receive real-time alarm notifications |
| `0xa0` | `LoginRequest` | C → D | Authenticate session (legacy, extended, or V4 2-step challenge-response) |
| `0xa1` | `KeepAliveRequest` | C → D | Session heartbeat |
| `0xa4` | `QuerySystemInfo` | C → D | Query serial number, firmware version, build info, capabilities |
| `0xa5` | `QueryRecordRequest` | C → D | Binary recording search |
| `0xa8` | `QueryChannelTitles` | C → D | Read channel names |
| `0xb0` | `LoginResponse` | D → C | Auth result, challenge (`realm`/`random`), `LoginId`, channel count |
| `0xb1` | `KeepAliveResponse` | D → C | Heartbeat acknowledgement |
| `0xb4` | `QuerySystemInfoResponse` | D → C | System info payload |
| `0xb5` / `0xb6` | `QueryRecordResponse` | D → C | Binary recording search results |
| `0xb8` | `QueryChannelTitlesResponse` | D → C | `&&`-separated channel titles |
| `0xbc` | `MediaData` | D → C | Snapshot JPEG chunks (control socket) or DHAV stream chunks (media socket) |
| `0xc2` | `PlaybackByTime` | C → D | Time-range playback / recording download |
| `0xc6` | `ModifyChannelTitles` | C → D | Update channel titles |
| `0xf1` | `ConnectionRelationship` | C ↔ D | Bind secondary TCP socket to an existing `LoginId` (RealPlay/Playback/Download/Talk) |
| `0xf6` | `JsonRpc` | C ↔ D | Tunneled DHIP JSON-RPC request/response inside an authenticated DVR-IP session |

---

## 2. Authentication (`0xa0` / `0xb0`)

`DahuaSharp` supports four DVR-IP authentication modes (`DvripLoginMode`):

1. **`LegacyPlain`**: 8-byte ASCII username at `hdr[8..15]` and password at `hdr[16..23]`.
2. **`OldDigest`**: 8-character proprietary MD5 digest (`DahuaPasswordHasher.ComputeOldDigest`) mapping each pair of MD5 bytes into `[0-9A-Za-z]`.
3. **`Extended`**: Credentials longer than 8 characters passed as `username&&password` in `ExtraData` (`hdr[24]=0x04`, `hdr[25]=0x01`, `hdr[28]=0x01`, `hdr[30..31]=0xa1 0xaa`).
4. **`ChallengeResponse` / `Auto` (V4.000+)**:
   - **Step 1 (Init)**: `hdr[0]=0xa0`, `hdr[1]=0x05`, `hdr[3]=0x60`, `hdr[24]=0x05`, `hdr[25]=0x02`, `hdr[27]=0x01`, `hdr[28]=0x01`, `hdr[30..31]=0xa1 0xaa`, `ExtraData = "{user}&&"`.
   - **Device Challenge (`0xb0`)**: `hdr[8]=0x02` (challenge required) with `ExtraData` lines `Realm:<realm>` and `Random:<random>`.
   - **Step 2 (Reply)**: `hdr[27]=0x06`, `hdr[28]=0x00`, `ExtraData = "{user}&&{response}\0Random:{clientNonce}\r\n\r\n"`, where:
     ```text
     HA1      = MD5_UPPER("{user}:{realm}:{password}")
     response = MD5_UPPER("{user}:{random}:{HA1}")
     ```
   - **Final `0xb0` Response**:
     - `hdr[8] == 0x00`: success (`hdr[10]` = channel count, `hdr[16..19]` = `LoginId`, `ExtraData` may include `MAC:...`).
     - `hdr[8] != 0x00`: failure with `hdr[9]` mapped to `DvripLoginErrorCode` (e.g. `InvalidPassword`, `UserNotFound`, `AccountLocked`, `UserBlacklisted`, `MaxConnectionsReached`).

---

## 3. Device Clock (`0x24`) and `DH_TIME`

### Packed 32-bit `DH_TIME` (`DahuaTimeCodec`)
Used in DHAV frame headers and binary recording queries (`0xa5`/`0xc2`):

| Bits | Width | Field | Range |
|---|---:|---|---|
| `26..31` | 6 | Year offset | `year - 2000` (`0..63`) |
| `22..25` | 4 | Month | `1..12` |
| `17..21` | 5 | Day | `1..31` |
| `12..16` | 5 | Hour | `0..23` |
| `6..11` | 6 | Minute | `0..59` |
| `0..5` | 6 | Second | `0..59` |

### `0x24` Get/Set Clock Layout
Modern V4 DVRs return/accept **6 direct bytes** at `header[16..21]`:
```text
header[16] = year - 2000
header[17] = month   (1..12)
header[18] = day     (1..31)
header[19] = hour    (0..23)
header[20] = minute  (0..59)
header[21] = second  (0..59)
```
`DvripDeviceProtocol.ParseGetTimeResponse` decodes the 6-byte layout first and falls back to 32-bit `DH_TIME` for older firmware.

---

## 4. Live Streaming (`0xf1` + `0x11` → `0xbc`)

Live video streaming uses **two TCP connections**:
1. **Control connection** (already authenticated via `0xa0`, holds `LoginId`).
2. **Secondary media connection**:
   - Opens a new TCP socket to `host:37777`.
   - Sends `0xf1` (`ConnectionRelationship`) with `hdr[8..11] = LoginId`, `hdr[12] = subConnectionType` (`0x01`=RealPlay, `0x02`=Playback, `0x03`=Download), `hdr[13] = channel + 1` (1-based), `hdr[14] = streamType` (`0`=Main, `1`=SubStream1, `2`=SubStream2).
   - Waits for the 32-byte `0xf1` ACK from the DVR.
3. **Start stream on the control connection**:
   - **Channels `0..15`**: Sends `0x11` (`hdr[3]=0x01`, `hdr[8+ch]=0x01`, optional 16-byte `ExtraData` carrying `streamType` at `[ch]` for sub-streams).
   - **Channels `>= 16` (32/64-channel NVRs)**: Sends `0x11` (`hdr[3]=0x01`, `hdr[26]=0x08`) with ASCII `ExtraData`:
     ```text
     ChannelName:{channel}\r\nStream:{streamType}\r\nOperate:{1|0}\r\nProtocol:tcp\r\n\r\n
     ```
4. **Media delivery**:
   - The DVR streams `0xbc` (`MediaData`) frames on the **media socket**, whose `ExtraData` carries a continuous **DHAV** byte stream.
5. **Stop stream**:
   - Sends `0x11` (`hdr[3]=0x01`, `hdr[8+ch]=0x00`) on the control connection and closes the media socket.

> **Multi-camera note**: Because `0x11` header bytes `[8..23]` represent a per-channel state array on a control session, opening multiple concurrent camera streams is safest with one `DvripSession` per camera stream (or synchronized channel state management).

---

## 5. DHAV Container Format (`DhavStreamParser`)

Each DHAV frame is wrapped by a 24-byte header, variable-length extended headers, raw elementary payload (H.264/H.265 Annex-B or audio), and an 8-byte trailer:

```text
+-----------------------+------------------+------------------+-----------------------+
| "DHAV" Base Header    | Extended Headers | Media Payload    | "dhav" Trailer        |
| (24 bytes)            | (extLen bytes)   | (N bytes)        | (8 bytes)             |
+-----------------------+------------------+------------------+-----------------------+
```

### 24-byte Base Header
- `0..3`: `"DHAV"` magic (`44 48 41 56`)
- `4`: `FrameType` (`0xfd`=Video I-Frame, `0xfc`=Video P-Frame, `0xfe`=Video B-Frame, `0xf0`=Audio, `0xf1`=Info, `0xfb`=Snapshot)
- `5`: `SubType`
- `6`: `Channel` (0-based)
- `7`: `SubFrameIndex`
- `8..11`: `Sequence` (`uint32 LE`)
- `12..15`: `TotalLength` (`uint32 LE`, includes base header + extended headers + payload + trailer)
- `16..19`: `RawTimestamp` (32-bit `DH_TIME`)
- `20..21`: `TimestampMs` (`uint16 LE`)
- `22`: `extLen` (`byte`)
- `23`: `HeaderChecksum` (sum of bytes `0..22` modulo `256`)

### Extended Headers (TLV-like tags inside `extLen`)

| Tag | Length | Layout |
|---:|---:|---|
| `0x80` | 4 | `[0x80, reserved/codec, width/8, height/8]` |
| `0x81` | 4 | `[0x81, gop/info, videoCodec, frameRate]` (`0x02`/`0x08`=H.264, `0x0c`=H.265, `0x01`=MPEG4, `0x03`=MJPEG, `0x04`=MPEG2) |
| `0x82` | 8 | `[0x82, 0x00, 0x00, 0x00, width LE16, height LE16]` (for >2040px / 4MP / 4K streams, e.g. `2560x1440` H.265) |
| `0x83` | 4 | `[0x83, channels, audioCodec, sampleRateIndex]` (`0x07`/`0x0e`=G.711A, `0x0a`/`0x16`=G.711U, `0x1a`=AAC, `0x1c`=PCM, `0x15`=ADPCM) |
| `0x88` | 8 | 8-byte metadata block (common on I-frames) |
| `0x94` | 4 | 4-byte stream/frame flags |
| `0xb0` | `4 + len` | `[0xb0, reserved, len LE16, data...]` |

### 8-byte Trailer
- `0..3`: `"dhav"` magic (`64 68 61 76`)
- `4..7`: `TotalLength` (`uint32 LE`, must match header `TotalLength`)

If garbage bytes or a false `"DHAV"` signature appear in the stream, `DhavStreamParser` automatically advances and resynchronizes (`ResyncEvents`, `DiscardedBytes`).

---

## 6. JSON-RPC over Port 37777 (`0xf6` and `DHIP`)

Dahua/Intelbras devices expose JSON-RPC methods (`magicBox.getDeviceType`, `magicBox.getSerialNo`, `configManager.getConfig`, `mediaFileFind.*`, `eventManager.attach`, etc.) through two transports on port `37777`:

1. **Tunneled `0xf6` inside DVR-IP (`DvripSession.InvokeJsonRpcAsync`)**:
   - Works on DVRs that require `0xa0` login first (such as Intelbras MHDX V4.000).
   - Wraps the JSON payload in a 32-byte `0xf6` DVR-IP frame (`hdr[8..11]=sessionId`, `hdr[12..15]=requestId`, `hdr[16..19]=jsonLen`, `hdr[24..27]=jsonLen`).
2. **Standalone `DHIP` (`DhipClient`)**:
   - Uses a 32-byte `0x20 00 00 00 "DHIP"` header (`DhipPacket`) directly on TCP `37777` without prior `0xa0` login, authenticating via 2-step `global.login`.
   - `DhipPacket.ToDvripF6Frame()` and `DhipPacket.FromDvripF6Frame()` convert seamlessly between both formats.

---

## 7. Live-Tested Compatibility Matrix

| Device | Firmware | Auth `0xa0` V4 | Info / Channels / Clock | Snapshot `0x11` | Live Stream `0xf1`+`0x11` (ch0–15 / ch16+) | DHAV Demux | Recordings (`0xf6`) |
|---|---|---|---|---|---|---|---|
| Intelbras **MHDX 1116** (18 ch XVR) | `4.000.00IB000.0` | ✅ | ✅ (18 ch) | ✅ | ✅ (H.264 Main/Sub) | ✅ (`0x80`/`0x81`/`0x94`) | ✅ |
| Intelbras **NVD 3332** (32 ch NVR) | `4.001.00IB001.0.R` | ✅ | ✅ (32 ch) | ✅ (ch0 & ch18) | ✅ (ch0 H.265 2560×1440 & ch18 Sub) | ✅ (`0x82`/`0x81` HEVC) | ✅ |
