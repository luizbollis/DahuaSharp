# DahuaSharp

#### [EN]
Lightweight .NET 8 C# library for Dahua and Intelbras DVRs over the binary DVR-IP protocol (TCP port 37777) and HTTP CGI.

Currently implemented:
- 32-byte header + `ExtraData` DVR-IP framing (`DvripFrame`) and async TCP transport (`DvripTransport`).
- Async DVR-IP session (`DvripSession`): `LegacyPlain`, `OldDigest` (8-char MD5), `Extended` (>8-char credentials), 2-step `ChallengeResponse` (double-MD5 `Default`), keep-alive (`0xa1`/`0xb1`), and logout (`0x0a`).
- Device queries & control: system info (`0xa4`/`0xb4`: serial, software version, build info, capabilities), channel titles get/set (`0xa8`/`0xc6`), DVR clock get/set (`0x24` + `DahuaTimeCodec`), and reboot/shutdown (`0x60`).
- DHIP JSON-RPC over TCP port 37777 (`DhipPacket` + `DhipClient`, including `0xf6` interoperability): 2-step `global.login` (`Default` / `OldDigest` / `Basic`), `global.keepAlive`, `global.logout`, and generic `InvokeAsync`.
- `DHAV` media container parser & demuxer (`DhavStreamParser` + `DhavDemuxer`): incremental streaming parse, extended header metadata (H.264/H.265 resolution/FPS, G.711/PCM/AAC audio), automatic resync, and elementary stream / `.dav` extraction.
- Live streaming & async snapshot over port 37777 (`DvripSession.OpenLiveStreamAsync`, `DvripMediaStream`, `GetSnapshotAsync`): secondary `0xf1` connection binding + `0x11` RealPlay (Main/Sub-stream) yielding `IAsyncEnumerable<DhavFrame>` from `0xbc` packets.
- PTZ control & real-time events (`DvripPtzProtocol`, `DvripSession` PTZ helpers `0x12`, `DvripAlarmProtocol` `0x68`, and `DhipClient.AttachEventsAsync` / `ReadEventStreamAsync` via `eventManager.attach`).
- Recordings search, playback & download (`DvripRecordProtocol` `0xa5`/`0xc2`, `DvripSession.QueryRecordsAsync` / `OpenPlaybackStreamAsync` / `DownloadRecordingAsync`, and `DhipClient.FindRecordingsAsync` via `mediaFileFind.*`).
- Legacy `DvrClient` (channel titles and JPG snapshots over port 37777) and `HttpDvrClient` (`cgi-bin/snapshot.cgi`).

#### [PT-BR]
Biblioteca leve em C# (.NET 8) para acesso a DVRs Dahua e Intelbras via protocolo binário DVR-IP (TCP porta 37777) e HTTP CGI.

Implementado atualmente:
- Framing DVR-IP (cabeçalho de 32 bytes + `ExtraData` em `DvripFrame`) e transporte TCP assíncrono (`DvripTransport`).
- Sessão DVR-IP assíncrona (`DvripSession`): autenticação `LegacyPlain`, `OldDigest` (MD5 de 8 caracteres), `Extended` (credenciais > 8 caracteres), `ChallengeResponse` em 2 etapas (double-MD5 `Default`), keep-alive (`0xa1`/`0xb1`) e logout (`0x0a`).
- Consultas e controle do dispositivo: informações do sistema (`0xa4`/`0xb4`: serial, versão, data de build, capacidades), leitura/edição de títulos de canais (`0xa8`/`0xc6`), leitura/ajuste do relógio (`0x24` + `DahuaTimeCodec`) e reboot/shutdown (`0x60`).
- Protocolo DHIP (JSON-RPC sobre TCP porta 37777 em `DhipPacket` + `DhipClient`, com interoperabilidade `0xf6`): login em 2 etapas `global.login` (`Default` / `OldDigest` / `Basic`), `global.keepAlive`, `global.logout` e chamadas genéricas `InvokeAsync`.
- Parser e demuxer de mídia `DHAV` (`DhavStreamParser` + `DhavDemuxer`): parsing incremental em stream, metadados estendidos (resolução/FPS H.264/H.265, áudio G.711/PCM/AAC), ressincronização automática e extração de Elementary Stream / `.dav`.
- Streaming ao vivo e snapshot assíncrono na porta 37777 (`DvripSession.OpenLiveStreamAsync`, `DvripMediaStream`, `GetSnapshotAsync`): sub-conexão `0xf1` + `0x11` RealPlay (Main/Sub-stream) entregando `IAsyncEnumerable<DhavFrame>` a partir dos pacotes `0xbc`.
- Controle PTZ e eventos em tempo real (`DvripPtzProtocol`, métodos PTZ `0x12` em `DvripSession`, notificações de alarme `0x68` em `DvripAlarmProtocol` e assinatura DHIP `eventManager.attach` em `DhipClient`).
- Busca, playback e download de gravações (`DvripRecordProtocol` `0xa5`/`0xc2`, `DvripSession.QueryRecordsAsync` / `OpenPlaybackStreamAsync` / `DownloadRecordingAsync` e `DhipClient.FindRecordingsAsync` via `mediaFileFind.*`).
- Clientes legados `DvrClient` (títulos de canais e snapshot JPG na porta 37777) e `HttpDvrClient` (`cgi-bin/snapshot.cgi`).

Quick Example (Async DVR-IP Session):
```csharp
await using var session = await DvripSession.ConnectAsync("192.168.13.37", 37777);
var login = await session.LoginAsync("admin", "admin", DvripLoginMode.Auto);
string serial = await session.GetSerialNumberAsync();
string[] channels = await session.GetChannelTitlesAsync();
DateTime dvrTime = await session.GetTimeAsync();
await session.LogoutAsync();
```

Legacy Example:
```csharp
using var client = new DvrClient("192.168.13.37");
client.Connect();
client.Login("admin", "admin");
string[] channels = client.GetChannelsTitles();
byte[] jpg = client.GetSnapshot(0);
client.Logout();
```

Build & Test:
```bash
dotnet test DahuaSharp.sln
```

Inspired by TaniDvr (http://tanidvr.sourceforge.net)
