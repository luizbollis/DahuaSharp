# DahuaSharp

#### [EN]
Lightweight .NET 8 C# library and CLI for Dahua and Intelbras DVRs over the binary DVR-IP / DHIP protocols (TCP port 37777) and HTTP CGI.

Features:
- **DVR-IP framing & async transport** (`DvripFrame`, `DvripTransport`): 32-byte header + `ExtraData`, fragmentation-safe async TCP I/O.
- **Modern port 37777 authentication** (`DvripSession`, `DahuaPasswordHasher`): `LegacyPlain`, `OldDigest` (8-char MD5), `Extended` (>8-char credentials), 2-step `ChallengeResponse` (`Default` double-MD5), keep-alive (`0xa1`/`0xb1`), and logout (`0x0a`).
- **Device queries & control**: system info (`0xa4`/`0xb4`: serial, firmware version, build date, capabilities), channel titles get/set (`0xa8`/`0xc6`), clock get/set (`0x24` + `DahuaTimeCodec`), and reboot/shutdown (`0x60`).
- **DHIP & `0xf6` JSON-RPC over TCP 37777** (`DvripSession.InvokeJsonRpcAsync`, `DhipPacket`, `DhipClient`): tunneled `0xf6` RPC inside DVR-IP sessions (`magicBox.*`, `mediaFileFind.*`) and standalone DHIP (`global.login`, `configManager.getConfig`, `eventManager.attach`).
- **DHAV streaming & demuxing** (`DhavStreamParser`, `DhavDemuxer`, `DvripMediaStream`): secondary `0xf1` connection + `0x11` RealPlay (Main/Sub-stream), `0xbc` media framing, incremental H.264/H.265/audio extraction, `.dav` output, and automatic resync.
- **PTZ, alarms & recordings**: binary PTZ (`0x12`), alarm notifications (`0x68`), async snapshot (`0x11` → `0xbc`), binary record search (`0xa5`/`0xb5`), playback/download (`0xc2`).
- **CLI utility (`DahuaSharp.Cli`)**: TaniDVR-style tool (`info`, `channels`, `snapshot`, `stream`, `ptz`, `events`, `records`, `download`, `demux`).
- **Complete C# sample (`DahuaSharp.Examples`)**: runnable end-to-end walkthrough of all library APIs.
- **Legacy compatibility**: `DvrClient` (port 37777) and `HttpDvrClient` (`cgi-bin/snapshot.cgi`).

#### [PT-BR]
Biblioteca e CLI leve em C# (.NET 8) para DVRs Dahua e Intelbras via protocolos binários DVR-IP / DHIP (TCP porta 37777) e HTTP CGI.

Recursos:
- **Framing DVR-IP e transporte assíncrono** (`DvripFrame`, `DvripTransport`): cabeçalho de 32 bytes + `ExtraData`, leitura TCP assíncrona resistente à fragmentação.
- **Autenticação moderna na porta 37777** (`DvripSession`, `DahuaPasswordHasher`): `LegacyPlain`, `OldDigest` (MD5 de 8 chars), `Extended` (credenciais > 8 chars), `ChallengeResponse` em 2 etapas (`Default` double-MD5), keep-alive (`0xa1`/`0xb1`) e logout (`0x0a`).
- **Consultas e controle do dispositivo**: informações do sistema (`0xa4`/`0xb4`: serial, versão, data de build, capacidades), leitura/edição de títulos de canais (`0xa8`/`0xc6`), relógio (`0x24` + `DahuaTimeCodec`) e reboot/shutdown (`0x60`).
- **DHIP e JSON-RPC `0xf6` sobre TCP 37777** (`DvripSession.InvokeJsonRpcAsync`, `DhipPacket`, `DhipClient`): RPC `0xf6` dentro da sessão DVR-IP (`magicBox.*`, `mediaFileFind.*`) e DHIP standalone (`global.login`, `configManager.getConfig`, `eventManager.attach`).
- **Streaming e demux `DHAV`** (`DhavStreamParser`, `DhavDemuxer`, `DvripMediaStream`): sub-conexão `0xf1` + `0x11` RealPlay (Main/Sub-stream), pacotes `0xbc`, extração incremental H.264/H.265/áudio, gravação `.dav` e ressincronização automática.
- **PTZ, alarmes e gravações**: PTZ binário (`0x12`), notificações de alarme (`0x68`), snapshot assíncrono (`0x11` → `0xbc`), busca binária (`0xa5`/`0xb5`) e playback/download (`0xc2`).
- **Utilitário CLI (`DahuaSharp.Cli`)**: ferramenta no estilo TaniDVR (`info`, `channels`, `snapshot`, `stream`, `ptz`, `events`, `records`, `download`, `demux`).
- **Exemplo completo em C# (`DahuaSharp.Examples`)**: projeto executável cobrindo todas as funções da biblioteca.
- **Compatibilidade legada**: `DvrClient` (porta 37777) e `HttpDvrClient` (`cgi-bin/snapshot.cgi`).

Quick Example (Async DVR-IP + Live DHAV Stream):
```csharp
await using var session = await DvripSession.ConnectAsync("192.168.13.37", 37777);
await session.LoginAsync("admin", "admin", DvripLoginMode.Auto);

string serial = await session.GetSerialNumberAsync();
byte[] jpg = await session.GetSnapshotAsync(channel: 0);

await using var live = await session.OpenLiveStreamAsync(channel: 0, DvripStreamType.Main);
await foreach (var frame in live.ReadDhavFramesAsync(ct))
{
    if (frame.IsVideo) { /* H.264/H.265 payload in frame.Payload */ }
}
await live.StopAsync();
await session.LogoutAsync();
```

CLI Examples (`DahuaSharp.Cli`):
```bash
dotnet run --project DahuaSharp.Cli -- info --host 192.168.13.37 --user admin --pass admin
dotnet run --project DahuaSharp.Cli -- snapshot --host 192.168.13.37 --user admin --pass admin --channel 0 --out ch0.jpg
dotnet run --project DahuaSharp.Cli -- stream --host 192.168.13.37 --user admin --pass admin --channel 0 --seconds 10 --out ch0.h264 --dav ch0.dav
dotnet run --project DahuaSharp.Cli -- events --host 192.168.13.37 --user admin --pass admin --codes VideoMotion,VideoLoss
dotnet run --project DahuaSharp.Cli -- demux --in ch0.dav --out ch0.h264 --audio ch0.raw
```

Build & Test:
```bash
dotnet test DahuaSharp.sln
```

Documentation / Documentação:
- [API Reference & Guide](Docs/API.md)
- [CLI Reference](Docs/CLI.md)
- [Wire Protocol Specification (DVR-IP / DHIP / DHAV)](Docs/PROTOCOL.md)
- [Complete C# Sample](DahuaSharp.Examples/Program.cs)

Inspired by TaniDvr (http://tanidvr.sourceforge.net)
