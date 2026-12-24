# DahuaSharp — C# API Reference & Guide

Complete guide to using the `DahuaSharp` (.NET 8) library. A runnable end-to-end sample demonstrating all APIs is available in [DahuaSharp.Examples/Program.cs](../DahuaSharp.Examples/Program.cs).

---

## 1. Connecting & Authenticating (`DvripSession`)

Namespace: `DahuaSharp.Client`, `DahuaSharp.Auth`

```csharp
using DahuaSharp.Auth;
using DahuaSharp.Client;

await using var session = await DvripSession.ConnectAsync(
    host: "192.168.13.37",
    port: 37777,
    timeout: TimeSpan.FromSeconds(10),
    cancellationToken: ct);

DvripLoginResult login = await session.LoginAsync("admin", "admin", DvripLoginMode.Auto, ct);

Console.WriteLine($"LoginId={login.LoginId}, Channels={login.ChannelCount}, MAC={login.MacAddress}");

// Heartbeat (recommended every 20–30s on long-lived sessions)
DvripKeepAliveResult hb = await session.KeepAliveAsync(ct);

// Clean logout
await session.LogoutAsync(ct);
```

### Login Modes (`DvripLoginMode`)
- `Auto` *(recommended)*: Starts V4 2-step `ChallengeResponse` (`Default` uppercase double-MD5).
- `ChallengeResponse`: Explicit V4 2-step challenge-response.
- `Extended`: Extended `user&&pass` framing for credentials > 8 characters.
- `OldDigest`: Legacy 8-char Dahua MD5 digest (`DahuaPasswordHasher.ComputeOldDigest`).
- `LegacyPlain`: Legacy 8-char plain ASCII credentials.

### Exceptions
- `LoginException`: Thrown on auth failure; exposes `ErrorCode` (`DvripLoginErrorCode`), `Result` (`DvripLoginResult`), and raw status details.
- `ProtocolException`: Thrown on unexpected opcodes or malformed frames.
- `DhipException`: Thrown on JSON-RPC error responses (exposes `ErrorCode` matching `DhipErrorCodes`).

---

## 2. Device Information, Channels, Clock & Control

Namespace: `DahuaSharp.Client`, `DahuaSharp.Device`

```csharp
string model   = await session.GetDeviceTypeViaJsonRpcAsync(ct); // via 0xf6 magicBox.getDeviceType
string serial  = await session.GetSerialNumberAsync(ct);         // 0xa4 type 0x07
string version = await session.GetSoftwareVersionAsync(ct);      // 0xa4 type 0x08
var buildInfo  = await session.GetVersionInfoAsync(ct);          // 0xa4 type 0x10 (BuildDate)
var caps       = await session.GetCapabilitiesAsync(ct);         // 0xa4 type 0x1b

// Channels (0xa8 / 0xc6)
string[] titles = await session.GetChannelTitlesAsync(ct);
await session.SetChannelTitlesAsync(new[] { "Entrance", "Garage" }, ct);

// Clock (0x24)
DateTime dvrClock = await session.GetTimeAsync(ct);
await session.SetTimeAsync(DateTime.Now, ct);

// Power control (0x60)
await session.RebootAsync(ct);
await session.ShutdownAsync(ct);
```

---

## 3. Snapshots & Live DHAV Streaming

Namespace: `DahuaSharp.Client`, `DahuaSharp.Streaming`, `DahuaSharp.Media`

### Async Snapshot (`0x11` → `0xbc`)
```csharp
byte[] jpegBytes = await session.GetSnapshotAsync(channel: 0, ct);
await File.WriteAllBytesAsync("ch0.jpg", jpegBytes, ct);
```

### Live RealPlay Stream & Demuxing (`0xf1` + `0x11` → `0xbc`)
```csharp
await using var live = await session.OpenLiveStreamAsync(
    channel: 0,
    streamType: DvripStreamType.Main, // Main, SubStream1, SubStream2
    cancellationToken: ct);

await using var videoOut = File.Create("ch0.h264");
await using var audioOut = File.Create("ch0.raw");
await using var davOut   = File.Create("ch0.dav");

var demuxer = new DhavDemuxer(videoOut, audioOut, davOut, waitForKeyFrame: true);

await foreach (DhavFrame frame in live.ReadDhavFramesAsync(retainRawFrame: true, cancellationToken: ct))
{
    if (frame.IsKeyFrame)
    {
        Console.WriteLine($"{frame.VideoCodec} {frame.Width}x{frame.Height} @ {frame.FrameRate}fps");
    }
    await demuxer.ProcessFrameAsync(frame, ct);
}

await live.StopAsync(CancellationToken.None);
```

### Offline `.dav` Parsing & Demuxing
```csharp
await using var input = File.OpenRead("recording.dav");
await using var h264  = File.Create("recording.h264");
await using var audio = File.Create("recording.raw");

var demuxer = new DhavDemuxer(h264, audio, waitForKeyFrame: true);
DhavDemuxStats stats = await demuxer.DemuxAsync(input, cancellationToken: ct);
```

For low-level incremental parsing of arbitrary byte chunks:
```csharp
var parser = new DhavStreamParser(retainRawFrame: false);
parser.Feed(chunkSpan, frame =>
{
    // frame.FrameType, frame.VideoCodec, frame.Width, frame.Height, frame.FrameRate, frame.Payload
});
```

---

## 4. PTZ Control (`0x12`)

Namespace: `DahuaSharp.Client`, `DahuaSharp.Ptz`

```csharp
// Continuous pan/tilt/zoom movement
await session.StartPtzMoveAsync(channel: 0, DvripPtzCommand.Right, speed: 4, ct);
await Task.Delay(500, ct);
await session.StopPtzMoveAsync(channel: 0, DvripPtzCommand.Right, speed: 4, ct);

// Presets
await session.GotoPresetAsync(channel: 0, presetIndex: 1, ct);
await session.SetPresetAsync(channel: 0, presetIndex: 1, ct);
await session.ClearPresetAsync(channel: 0, presetIndex: 1, ct);
```

Supported `DvripPtzCommand` values include directional moves (`Up`, `Down`, `Left`, `Right`, diagonals), optics (`ZoomIn`, `ZoomOut`, `FocusNear`, `FocusFar`, `IrisOpen`, `IrisClose`), and preset commands (`PresetGoto`, `PresetSet`, `PresetClear`).

---

## 5. Recording Search, Playback & Download

Namespace: `DahuaSharp.Client`, `DahuaSharp.Recordings`

### Search Recordings via `0xf6` JSON-RPC (`mediaFileFind.*`) *(recommended for V4 DVRs)*
```csharp
var query = new DahuaRecordQuery
{
    Channel = 0,
    StartTime = DateTime.Today,
    EndTime = DateTime.Now
};

IReadOnlyList<DahuaRecordingInfo> files = await session.FindRecordingsViaJsonRpcAsync(
    query,
    pageSize: 50,
    cancellationToken: ct);

foreach (var rec in files)
{
    Console.WriteLine($"{rec.StartTime:HH:mm:ss}..{rec.EndTime:HH:mm:ss} ({rec.LengthBytes:N0} B) {rec.FilePath}");
}
```

### Binary Search (`0xa5`) & Download (`0xc2`)
```csharp
// Binary search (legacy / older firmware)
var legacyRecs = await session.QueryRecordsAsync(query, ct);

// Download time range into a .dav stream with progress reporting
await using var outFile = File.Create("clip.dav");
var progress = new Progress<long>(bytes => Console.Write($"\r{bytes:N0} B"));

long totalBytes = await session.DownloadRecordingAsync(
    channel: 0,
    startTime: DateTime.Today.AddHours(10),
    endTime: DateTime.Today.AddHours(10).AddMinutes(1),
    destination: outFile,
    progress: progress,
    cancellationToken: ct);
```

---

## 6. JSON-RPC (`0xf6` via `DvripSession` and Standalone `DhipClient`)

### Generic `0xf6` RPC over an authenticated `DvripSession`
```csharp
DhipResponse resp = await session.InvokeJsonRpcAsync(
    method: "configManager.getConfig",
    @params: new { name = "ChannelTitle" },
    cancellationToken: ct);
```

### Standalone `DhipClient` (for devices supporting direct `0x20 DHIP` on port 37777)
```csharp
await using var dhip = await DhipClient.ConnectAsync("192.168.13.37", 37777, cancellationToken: ct);
await dhip.LoginAsync("admin", "admin", ct);

string serial = await dhip.GetSerialNoAsync(ct);
string model  = await dhip.GetDeviceTypeAsync(ct);
var cfg       = await dhip.GetConfigAsync("ChannelTitle", cancellationToken: ct);
var recs      = await dhip.FindRecordingsAsync(query, pageSize: 50, cancellationToken: ct);

// Real-time event stream (VideoMotion, VideoLoss, AlarmLocal, etc.)
DhipEventSubscription sub = await dhip.AttachEventsAsync(new[] { "VideoMotion", "VideoLoss" }, ct);
await foreach (DahuaEvent ev in dhip.ReadEventStreamAsync(sub, ct))
{
    Console.WriteLine($"{ev.Timestamp:HH:mm:ss} Code={ev.Code} Action={ev.Action} Index={ev.Index}");
}
await dhip.DetachEventsAsync(sub, CancellationToken.None);
await dhip.LogoutAsync(CancellationToken.None);
```

---

## 7. Concurrency & Best Practices

- **Control socket serialization**: A single `DvripSession` wraps one TCP control socket (`DvripTransport`). Do not call concurrent request/response methods (e.g. `GetSnapshotAsync`, `KeepAliveAsync`, `InvokeJsonRpcAsync`) on the same `DvripSession` simultaneously without a `SemaphoreSlim`.
- **Multi-camera live view**: Open one `DvripSession` per concurrent camera stream (or serialize `0x11` control calls) so each channel receives its own isolated secondary TCP socket and `0x11` state.
- **Keep-alive**: Call `KeepAliveAsync` every 20–30 seconds on idle control sessions to prevent DVR-side session expiration.
- **Clean disposal**: Always `await using` `DvripSession`, `DvripMediaStream`, and `DhipClient` (and call `StopAsync` / `LogoutAsync`) to avoid exhausting the DVR's concurrent connection limit.

---

## 8. Legacy Clients

Preserved for backward compatibility with the original `DahuaSharp` API:
- `DvrClient`: Synchronous port 37777 client (`Connect`, `Login`, `GetChannelsTitles`, `GetSnapshot`, `Logout`).
- `HttpDvrClient`: HTTP Digest client for `cgi-bin/snapshot.cgi?channel=<n>`.
