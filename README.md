# ESPB Desktop Client

A Windows WPF desktop application and cross-platform .NET 10 client library (`Espb.ControlClient`) for translating LLVM-IR bytecode (`.bc`) to `.espb` modules and remotely managing ESP32 devices over CoAP UDP.

## Components

- **`ESPB_Desktop_Client`** (`ESPB_Desktop_Client.csproj`): Dark-themed WPF application (`net10.0-windows`) with two integrated workspaces: **Translation API** and **Device Manager**.
- **`Espb.ControlClient`** (`Espb.ControlClient/Espb.ControlClient.csproj`): Cross-platform .NET 10 library implementing the 14-byte CRC32-protected `espb_mgr_ctl` binary protocol, `CoapUdpTransport` (RFC 7252 CoAP v1 POST with `Content-Format: 42`), chunked Flash/RAM streaming, typed argument encoding, and transition error diagnostics.
- **`Espb.ControlClient.Tests`** (`Espb.ControlClient.Tests/Espb.ControlClient.Tests.csproj`): xUnit test suite covering frame encoding/decoding, CoAP `Content-Format: 42`, small-chunk Flash upload, transition rollback reports, `RebootAsync`, and error hints.

## Features

### 1. Translation API Tab
- **Selectable translation backend**: choose Cloud (REST API) or Local (run a locally installed `LLVM_ESPB.dll` / `.exe`).
- **Cloud translation**: Convert LLVM bitcode (`.bc`) files using `http://espb.runasp.net/api/v1` (`GET /limits`, `POST /translate`); API key and quota apply only to this mode.
- **Local translation**: invoke the selected translator process directly, passing the same BC, hints, IDF symbols, and custom symbols. The client checks the exit code and output file, uses a temporary output to preserve an existing result on failure, and does not require an API key.
- **Additional Inputs**: Supports Hints files, IDF symbol definitions, and custom symbol mappings.
- **Default Optimizations**: both backends use Register Patching, Peephole Optimization, LLVM Optimizations, Call Result Optimizations, Alloca Optimization, and Compaction. The local backend passes `--patch-regs`; the remaining optimizations follow the translator's enabled defaults.
- **Direct Handoff**: Click **Load in Device Manager →** right after translation to pre-load the generated `.espb` file into the Device Manager tab.

### 2. Device Manager Tab (`Espb.ControlClient` over CoAP UDP)
- **Connection & Telemetry**: Connect/Ping, Disconnect, Refresh, **Abort Session** (discards an interrupted Flash/RAM upload session, with live session state & byte counter in the status strip), **Reboot** (with automatic `PING` reconnection polling and **Cancel** support), plus a full **Capabilities** inspector (`ExecCaps`, `SrcCaps`, `FeatCaps`, `espb_src`/`espb_aot` partitions, limits, and heap).
- **Module Table & Lifecycle**: View all Flash manifest entries and active slots (paginated `LIST`), **Start** (using optional `Entry Args`), **Stop** (signals cooperative stop `ESPB_SLOT_STOP` and drains workers up to `stop_timeout_ms`), **Stop All**, **Run Sequence**, toggle **Enabled** / **AutoStart** / **Quarantine**, and **Remove** with `Cascade`, `AOT Cache`, `Rollback`, `Persist`, and `Stop Others` flags.
- **Upload / Manifest / RAM**: Browse `.espb` files with automatic size & CRC32 inspection, stream to Flash (`espb_src`) with progress bar and optional auto-upsert, configure `Module ID`, `Ver`, `Order`, `MaxBoot` (quarantine threshold), `Role`, `Exec Policy` (`Auto`, `Interp`, `Jit`, `AotXipOnly`, `AotForceRecompile`), `Source Mode` (`MmapZeroCopy`, `RamCopy`), `Entry`/`Deinit` exports, dependencies, and `Entry Args`, or run ephemeral modules directly in RAM (**Run in RAM**).
- **Call / Switch / Activate Set**: Invoke exported module functions (`CALL_EXPORT`) with typed arguments (`i32`, `u32`, `i64`, `u64`, `f32`, `f64`), atomically replace modules (`SWITCH` with cooperative `ESPB_STOP_UPDATE` drain and rollback), or activate a module profile (`ACTIVATE_SET`).
- **Actionable Diagnostics**: Transition failures (`ROLLBACK_FAILED`) log the full device diagnostic payload (original status, rollback status, failed module ID, remaining active IDs) alongside human-readable hints for `BusyState`, `BusyRefcount`, and `RollbackFailed`.

## Requirements

- **WPF Desktop App**: Windows OS with .NET 10.0 SDK/Runtime (and optionally an API key from `http://espb.runasp.net/` for the Translation API tab).
- **`Espb.ControlClient` Library & Tests**: Cross-platform .NET 10.0 SDK (Windows / Linux / macOS).

## Building & Testing

```bash
# Cross-platform client library & xUnit tests
dotnet test Espb.ControlClient.Tests/Espb.ControlClient.Tests.csproj -c Release

# Full Windows WPF desktop application
dotnet build ESPB_Desktop_Client.csproj -c Release
```

The compiled desktop executable is emitted under `bin/Release/net10.0-windows/`.

## License

`ESPB_Desktop_Client` and `Espb.ControlClient` are **dual-licensed**:

* **Open Source — GNU AGPLv3 ([`LICENSE`](LICENSE))**: Free to use, modify, and redistribute under the terms of the GNU Affero General Public License v3.0 (including source-disclosure obligations for derivative works and network-accessible services under Section 13).
* **Commercial License ([`COMMERCIAL-LICENSE.md`](COMMERCIAL-LICENSE.md))**: Available for closed-source embedding of `Espb.ControlClient`, proprietary desktop/CLI tools, OEM bundling, and commercial distribution without AGPLv3 source disclosure. Offered as **License-Only** (no support/SLA included). Contact `smersh@bk.ru` or visit [Boosty](https://boosty.to/espb).
* **Contributing ([`CONTRIBUTING.md`](CONTRIBUTING.md))**: All contributions are accepted under the dual-license Contributor License Agreement (CLA).
