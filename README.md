# ProtoSim

ProtoSim is a cross-platform industrial protocol simulator for Windows, macOS and Linux (C#, .NET 10, Avalonia UI with the Fluent theme). It simulates devices that real clients (SCADA, HMI, PLC programs) can talk to, and its own clients pull data in from external servers and devices. Each protocol is a plugin.

## Screenshots

### Simulated OPC UA device

![Simulated OPC UA device](docs/screenshots/opcua-device.png)

### Modbus device data

![Modbus device data view](docs/screenshots/modbus-device.png)

### Simulation controls

![Enable simulated values in the Simulation menu](docs/screenshots/simulation-menu.png)

### Logic designer

![Logic designer with program controls and color-coded status](docs/screenshots/logic-designer.png)

![Logic designer options menu](docs/screenshots/logic-options.png)

![Logic designer Panels menu](docs/screenshots/logic-panels.png)

## Features

**Local endpoints (simulated servers)**
- Run any number of devices at once, mixing protocols, each on its own port, with a start/stop control and live status. Duplicate devices, remove individual or selected devices, and clear all tags from the device tab.
- **Tags** map typed values (Bool, Int16/32/64, UInt16/32/64, Float32/64, String) onto protocol addresses. Import and export tags as CSV, append or overwrite during import, and select several tags for batch deletion.
- **Value simulation** per tag: ramp, sine, triangle, square, random, random walk, counter and toggle, each with its own min/max/period/step/update rate. String tags are not simulated. **None** holds the value still: it changes only when a client, you, a scenario or logic writes it. Tags can be imported and exported as CSV.
- **Lookup tables** (Simulation > Lookup Tables): tie tag name patterns such as `PMP-x.CNDx.DESC` to a fixed list of values. The number in the name picks the value, counted from a first number you choose, or the tags take the values in order, and matching String tags always hold it. Import and export as CSV or JSON.
- **Writeable** per tag, off by default: only ticked tags accept writes from external clients; the others can be read but not written. A writeable tag's simulation is set to None. The protocol's own "not writable" error comes back (Modbus exception 02, OPC UA `BadNotWritable`, BACnet write-access-denied, SNMP `notWritable`, IEC 61499 `INVALID_OPERATION`, HTTP 403); MQTT publishes and Sparkplug commands to it are dropped and logged. Internal-simulator tags remain locally editable. Tags bound to a read-only remote source are read-only in the grid, regardless of this endpoint permission.
- **Traffic log** with decoded summaries (and hex bytes for Modbus), filtering, pause, auto-scroll, and export to .log/.csv.
- **Global log viewer** (View > Log viewer) aggregates traffic from endpoints and clients, loads recent retained entries, and supports severity filtering, search, and export. Configure capture level, file output, daily/size rollover, file size, retention age/count, and folder. Settings are saved in `%LocalAppData%\ProtoSim\logging.json`; rolling JSONL files default to `%LocalAppData%\ProtoSim\Logs`.
- **Connections and statistics**: connected clients or sessions (with a button to drop each one), requests/s, errors and unanswered requests.
- **Fault injection** (applies while running): response delay and jitter, timeouts, error responses, and random disconnects.
- **Record and replay**: record every tag's value changes to a CSV (`offset_s,tag,value`) and play them back at 0.25–60× speed, optionally looping. Timestamped CSVs (e.g. historian exports) replay too. Replayed tags pause their simulation.
- **Logic designer**: drag-and-drop function block programs that read and write tags on *any* device in the project, so separate simulators behave like one real system (a Modbus level sensor driving an OPC UA pump command, a BACnet setpoint feeding a PID loop...). About 40 blocks: tag in/out, constants, clock, AND/OR/XOR/NOT, SR/RS latches, edge detection, comparisons and hysteresis, math, scale/limit/select, TON/TOF/TP timers, CTU/CTD counters, PID, first-order lag, integrator (tank), rate limiter, noise and dead time. Programs are reusable templates: they declare parameters (usually tags) that block settings use as `{Name}`, and each **instance** runs the program with its own tags and its own timer/counter/PID state, so 20 identical pumps are one program and 20 instance rows. The engine runs every instance at one configurable fixed scan rate with a constant time step and counts overruns. Live values show on the canvas for the chosen instance, feedback loops are allowed, edits apply while running, and everything is saved with the project. Programs and instances can be exported and imported as JSON or CSV so they can be developed outside ProtoSim ([docs/logic-programs.md](docs/logic-programs.md)). Open it from the **Logic** menu; palette and project-tag panels can be closed or hidden individually and restored from **Panels**, with the layout remembered between runs. The **Options** menu controls auto-run, restores the default panel layout, and docks or undocks the designer. Right-click a block to edit its properties or delete it; program and block settings are available from the selection editor. The color-coded run status is right-aligned beside the program selector, with program controls at the upper right.
- **Equipment model and dashboards** (Equipment > Equipment and dashboards, Ctrl+E): group local and remote tags into nested equipment nodes, marking each as an input or an output. Drag a node onto a dashboard to generate its simulation panel: a switch for every Bool input and a field for every number or text input of the node and the nodes under it; outputs are left out. Right-click a panel to remove it. Attach logic programs (templates) to any node and fill in their parameters for it. Saved with the project, and the same in the desktop app and the web UI.
- **Scenario scripts**: a timed script per device, saved with the project, e.g. `0 ramp Tank level from 20 to 80 over 30s`, `30s set Pump running = false`, `+5s fault error 50 code 4`, `60s device stop`, with `repeat` to loop. Run once or repeatedly, adjust playback speed, stop at any time, and restore fault settings changed by a scenario when it ends.
- **Project workflow**: create, open, save and save-as `.psim` projects; unsaved configuration changes offer Save, Discard or Cancel. Local tag values that are not simulated are remembered between runs, while the headless server persists every project change and the desktop app reconnects to the last server.

**Remote endpoints (protocol clients) and tag sources**
- **REMOTE ENDPOINTS > + Add** creates a client for any supported protocol. Its **Connection** tab comes first; configure the connection, add remote addresses to its tag grid, and use **Read / validate tags** or **Start** for continuous polling. Invalid addresses and remote protocol errors appear in the tag's Error column; they never become a valid zero value. Click the pencil beside its name to rename it.
- **Browse** is available for OPC UA, BACnet/IP, SNMP, MTConnect and Sparkplug B. Select a discovered tag and choose **Add selected tag**. Sparkplug browsing lists metrics from observed births. Protocols without browsing, including Modbus TCP/RTU, use manually entered addresses. Remote tag types are read-only in the client grid; only columns relevant to the protocol are displayed.
- Each **LOCAL ENDPOINTS** tag grid has a **Source** column: choose **Internal simulator** or a specific client/tag. Client-bound tags pause internal simulation. Local edits write through to writable remote sources; read-only sources disable value editing. Missing clients/tags and read failures remain visible errors rather than silently reverting to simulation.
- OPC UA access rights are queried from the remote server; protocol-defined inputs and MTConnect are read-only. Where the protocol cannot report per-tag write permissions (notably Modbus), **Allow writes** explicitly declares the remote access (off for newly typed tags); the remote device still enforces its permissions and rejected writes show an error.
- Remote endpoint tags also appear in the logic designer's project-tag directory as **Endpoint/Tag**, without internal IDs. Read them directly with tag-input blocks and use writable remote tags as outputs; read errors and denied writes are reported instead of silently substituting values. Double-click the value on a Tag in or Tag out block to change the selected instance's tag value when writable. Running logic or simulation can subsequently overwrite manual edits.
- Clients, their tag tables, groups, poll intervals, auto-start choices and endpoint source references are saved with the project and work on the headless server too. Existing network links are migrated to clients and source bindings when opened; the network wizard and link panel have been removed.
- Group remote endpoints just like local endpoints: right-click to create or move to a group, rename or ungroup it, or start/stop its members. Drag and drop to rearrange endpoints and move them between groups.
- Both navigation panels can be independently undocked and redocked. When docked together, drag the horizontal divider to resize them; the vertical divider adjusts the navigation width. Panel layout is remembered.
- **LAN discovery** compatibility remains available through the remote-endpoint menu (UDP 47900).

**Projects**
- Save and open `.psim` files (JSON). A project holds endpoints, settings, faults, tags and their values, Modbus memory, protocol clients, source bindings, and logic programs. Endpoints and clients can start automatically when a project opens. Older network links and client mappings are migrated to client tag tables and endpoint source references.
- Values of tags that hold still (simulation off for the tag, or the whole simulation switched off) are remembered when ProtoSim closes, without saving the project, and come back the next time the project opens. They are kept per project in `%LocalAppData%\ProtoSim\tag-values`; if the project file was saved after they were taken, the file's own values win.
- Command line: `ProtoSim.exe project.psim` opens a project. `ProtoSim.exe --demo modbus-tcp` or `--demo opc-ua` starts a running demo device with sample tags.
- Light, dark or system theme (View menu).

## Modbus TCP

![Modbus device data view](docs/screenshots/modbus-device.png)

| Function | Code |
|---|---|
| Read Coils / Discrete Inputs | 01 / 02 |
| Read Holding / Input Registers | 03 / 04 |
| Write Single Coil / Register | 05 / 06 |
| Diagnostics: Return Query Data | 08/00 |
| Write Multiple Coils / Registers | 15 / 16 |
| Mask Write Register | 22 |
| Read/Write Multiple Registers | 23 |
| Read Device Identification (basic, regular, individual) | 43/14 |

- Raw memory tables for coils, discrete inputs, input registers and holding registers. Values can be shown as unsigned, signed, hex, binary or ASCII, edited in place, and filled, cleared, randomized or numbered in bulk. Values that just changed are highlighted.
- Requests are checked against the spec's quantity limits and return the correct exception codes. Other settings: which unit IDs to answer (`*`, `1,2,10-20`), gateway exceptions 0x0A/0x0B for other unit IDs, unit 0 as broadcast, read-only mode, the size of each memory area, and the device identification strings.
- Tag addresses: `HR:0`, `IR:0`, `CO:0`, `DI:0` (0-based offsets), `40001` / `400001` (Modicon, 1-based), and `HR:10.3` (one bit of a register). Multi-register values can use any word order (ABCD, CDAB, BADC, DCBA).

### Modbus RTU

**Modbus RTU (serial)** runs a slave on a COM port (default 19200 8E1, unit 1, frames end after 3.5 character times), and **Modbus RTU over TCP** carries the same RTU frames (unit + PDU + CRC-16, no MBAP header) over TCP, like a serial device server. Both share the Modbus TCP request handler, memory tables and tag addresses. Bad-CRC frames are ignored, other unit IDs get no reply by default, and unit 0 is a silent broadcast. Use a virtual COM port pair such as com0com to test the serial slave without hardware.

## Modicon M580 (emulated PLC)

The **Modicon M580 (emulated PLC)** endpoint runs a Control Expert program instead of a register table, so clients see a PLC whose memory changes the way the real program would change it.

- **Program tab**: **Import program…** loads a Control Expert export. In Control Expert choose *File > Export project* and save it as `.XEF` (XML) or `.ZEF` (zipped XEF). `.STU` and `.STA` archives are closed binary formats and can't be read. Importing replaces the device's tags with one tag per variable (located variables keep their address, e.g. `%MW100`; the others are named by their path, e.g. `Motor1.Speed`). The tab shows the run state, cycle count, scan times, each section with its language and status, the source of the selected section, and any import warnings. **Run**, **Stop** and **Cold start…** work like the PLC's own commands. The program is saved in the project.
- **Runtime**: MAST and FAST tasks at their own periods with a watchdog (a section that runs too long halts the PLC, like a real one). Structured Text sections and SR subroutines run; DDTs, arrays, DFBs with ST bodies, the standard functions, and TON/TOF/TP, CTU/CTD/CTUD, R_TRIG/F_TRIG, SR/RS are supported, with integer wraparound and the common system bits and words (`%S0`, `%S4`–`%S7` clocks, `%S13`, `%S18`, `%S20`, `%SW0`, `%SW30`–`%SW32`, `%SW49`–`%SW53`). Ladder, FBD, SFC and IL sections are imported and shown but not run yet; the Status column says so.
- **Modbus TCP**: `%MW` is the holding-register table and `%M` the coil table, read and written with the usual function codes (FC 2 and 4 read the same `%M` and `%MW`). 32-bit values are stored low word first (CDAB) and structures follow M580 alignment, so addresses match the real controller.
- **UMAS** (Modbus function code 90) answers on the same port: identification, project information, the data dictionary (symbol table and types), reading and writing variables by reference, monitoring, and Start/Stop. This is what OFS (OPC Factory Server) and other Schneider tools use to browse symbols. The implementation follows the public protocol descriptions (Apache PLC4X) and **hasn't been tested against a real OFS yet**. Turn it off in the server settings to look like a plain Modbus device.
- **OPC DA clients**: ProtoSim has no OPC DA server of its own. Point OFS (or Kepware, Matrikon and similar Modbus/OPC DA bridges) at the device's IP address and port; OFS can use the symbols over UMAS, the others the `%MW`/`%M` addresses over Modbus.
- Tag addresses: variable names and paths (`Level`, `Motor1.Speed`, `Valves[2]`), located addresses (`%MW100`, `%MD10`, `%MF20`, `%M5`, `%MW10.3`, `%SW50`, `%S6`), and the Modbus forms `HR:100` / `400101`.
- A sample program is in [docs/samples/m580-tank-demo.xef](docs/samples/m580-tank-demo.xef). More detail in [docs/m580.md](docs/m580.md).

## OPC UA

Built on the official OPC Foundation .NET Standard stack (2.0.3).

- **Server:** each tag becomes a variable node in a folder tree under `Objects`. Every `.` or `/` in the address is a folder level: `BOB.MARY.SUE.PV` browses as Objects > BOB > MARY > SUE > PV, with the NodeId as typed (`ns=2;s=BOB.MARY.SUE.PV`). An optional root folder setting puts everything under one folder. An optional **Tag name prefix** is put in front of each tag's NodeId identifier without changing the folders: with `RPL10_FWM!`, the tag `MCUP01.PosFbAi` gets NodeId `ns=2;s=RPL10_FWM!MCUP01.PosFbAi`, which AVEVA GATEWAY can address as `/DA/s=RPL10_FWM!MCUP01.PosFbAi` when its `DA` alias points to the server's namespace URI. Addresses typed as `ns=…;s=…` or `/DA/s=0:…` are used exactly as typed. Nodes appear and disappear live as tags are added or removed, and simulated values are pushed to subscriptions.
- **Security:** None, Basic256Sha256 Sign, and Sign & Encrypt. Login can be anonymous, with a user name and password, or both. A self-signed application certificate is created on first start in `%LocalAppData%\ProtoSim\pki`, and untrusted client certificates can be accepted automatically.
- **Settings:** host name, port (4840), endpoint path, namespace URI, root folder, read-only mode, maximum sessions and minimum sampling interval.
- **Fault injection:** delay, simulated timeouts (`BadTimeout`), error responses (codes are mapped to OPC UA status codes such as `BadInternalError` and `BadNodeIdUnknown`), and closing sessions.

## Build and run

Requires the .NET 10 SDK on Windows, macOS or Linux. NuGet restores the packages on the first build.

```bash
dotnet build ProtoSim.slnx
```

```bash
dotnet test ProtoSim.slnx
```

```bash
dotnet run --project src/ProtoSim.App
```

Build output goes to `artifacts/`. If the repository sits in a very deep folder, it goes to `%TEMP%\ProtoSim\artifacts` instead, to stay under the Windows 260-character path limit.

### Standalone builds

Each build is a single self-contained executable, so the target computer doesn't need .NET:

```bash
dotnet publish src/ProtoSim.App -c Release -r win-x64 -o publish/win-x64
dotnet publish src/ProtoSim.App -c Release -r linux-x64 -o publish/linux-x64
dotnet publish src/ProtoSim.App -c Release -r linux-arm64 -o publish/linux-arm64
dotnet publish src/ProtoSim.App -c Release -r osx-arm64 -o publish/osx-arm64
dotnet publish src/ProtoSim.App -c Release -r osx-x64 -o publish/osx-x64
```

Any OS can build for any other. `linux-arm64` also covers a 64-bit Raspberry Pi OS with a desktop.

### Platform notes

- **Linux:** needs a desktop (X11, or Wayland through XWayland) and the usual libraries: on Debian or Ubuntu, `sudo apt install libx11-6 libice6 libsm6 libfontconfig1`.
- **macOS:** the published executable isn't signed. Run `xattr -d com.apple.quarantine ProtoSim` once, then `chmod +x ProtoSim`. Shortcuts use Command instead of Ctrl.
- **Ports below 1024** (Modbus 502, SNMP 161) need extra rights on Linux and on some macOS setups. Use a higher port in the device settings (such as 5020), or on Linux grant the executable `cap_net_bind_service` with `setcap`.
- **Serial ports** are named `COM3` on Windows, `/dev/ttyUSB0` on Linux (your user must be in the `dialout` group) and `/dev/cu.usbserial-XXXX` on macOS.
- **Settings and data** are stored in the per-user app data folder: `%LocalAppData%\ProtoSim`, `~/.local/share/ProtoSim` or `~/Library/Application Support/ProtoSim`.

## Headless server

ProtoSim can also run without a screen, as a service on a server, and be configured from another computer. `protosim-server` runs a project and serves an HTTPS configuration API (token authentication, self-signed certificate pinned by the client), and the desktop app connects to it with **File > Connect to server…**: the same windows then show and edit the server's project live, so it works exactly like a local project.

```bash
# On the simulator host: builds the server locally from source and updates it when master changes
curl -fsSL https://raw.githubusercontent.com/RizzDaddySolutions/ProtoSim/master/deploy/linux/setup-auto-update.sh | sudo bash
# On the Mac: builds ProtoSim.app
./deploy/macos/package-app.sh
```

See [docs/headless.md](docs/headless.md) for installation, security and the API.

## REST API

A local-only JSON API simulator (listens on `127.0.0.1`/`::1` only) with a configurable base URL, default `http://localhost:5080/api/v1`.

- **OAuth 2.0 client credentials** endpoint (`/oauth/token`) issuing HS256 JWTs. Each client has its own client ID, secret and optional scopes, managed on the **API clients** tab. Authentication can be turned off.
- **Simulated GET endpoints**: each tag's address is a path (e.g. `sensors/temperature`), simulated like any other protocol; PUT/PATCH/POST to the path writes the value.
- **JSON database** for everything else: `GET/POST /users`, `GET/PUT/PATCH/DELETE /users/{id}`, with json-server style filtering, sorting and paging. It is created once per device in `%LocalAppData%\ProtoSim\RestDatabases`, persists every change, and can be edited, recreated, exported and imported on the **Database** tab.

## MQTT

A built-in MQTT broker and MQTT client support.

- Server tags use topic names as addresses, publish tag updates, and accept external writes when marked Writeable.
- Broker settings include local bind address, TCP port, anonymous access, and optional user name/password authentication.
- The client subscribes to `+` and `#` topic filters or publishes payloads, with QoS and retain support plus optional TLS and login settings.
- Clients keep the latest value for every subscribed topic and can copy result rows into project tags.

## DNP3

A DNP3 TCP outstation/server and master/client built on `dnp3/1.8.0`.

- Binary inputs (`BI:<index>`), analog inputs (`AI:<index>`), counters (`C:<index>`), binary outputs (`BO:<index>`), and analog outputs (`AO:<index>`).
- Outstation settings include master and outstation addresses, unsolicited responses, network address/port settings, event behavior, and write permissions.
- Master operations include integrity and event polls, range reads, binary/analog commands, direct operate, and select-before-operate.
- DNP3 points participate in tags, write mapping, scenarios, logic, traffic logs, fault settings, and network links.

**License:** DNP3 support uses third-party code governed separately from ProtoSim's own source-available license. See [the DNP3 license notice](THIRD-PARTY-DNP3-LICENSE.txt) and [commercial licensing](COMMERCIAL-LICENSE.md).

## BACnet/IP

A BACnet/IP device (UDP 47808) built on the MIT-licensed [BACnet](https://github.com/ela-compil/BACnet) stack.

- Tag addresses are objects: `AI:1`, `AO:1`, `AV:3/Zone Setpoint`, `BI`/`BO`/`BV` (Bool), `MSI`/`MSO`/`MSV` (1..N), `CSV:1` (String).
- Who-Is/I-Am, Who-Has/I-Have, ReadProperty(Multiple) including ALL, WriteProperty(Multiple) with a 16-level priority array and relinquish default, Out_Of_Service on inputs.
- SubscribeCOV / SubscribeCOVProperty with COV increment, DeviceCommunicationControl, ReinitializeDevice and TimeSynchronization.

## SNMP agent

An SNMPv1/v2c agent (UDP 161) for simulating UPSs, PDUs, switches and other monitored equipment. Messages are encoded with the MIT-licensed [#SNMP](https://github.com/lextudio/sharpsnmplib) library.

- Tag addresses are scalar OIDs, e.g. `1.3.6.1.4.1.99999.1.1.0`, with an optional `:counter32`, `:gauge32`, `:timeticks`, `:counter64`, `:ipaddress`, `:truthvalue` or `:string` syntax.
- Built-in system group (sysDescr, sysObjectID, sysUpTime, sysContact, sysName, sysLocation, sysServices).
- Get, GetNext, GetBulk and atomic Set with v1 and v2c error semantics; read and write community strings.
- v2c traps: coldStart on start and, optionally, a trap carrying the values of each Set.

## IEC 61499

Writes, forces and watches function block pins directly in an IEC 61499 runtime through the standard **management protocol** (the XML commands of IEC 61499-1 over TCP, port 61499, framed as in the IEC 61499 compliance profile used by FBDK and Eclipse 4diac FORTE). The same plugin also simulates an IEC 61499 device that answers those commands, so a link or a test tool can be tried without a controller.

- Pins are addressed as `Resource.FB.Pin`, e.g. `RES0.PumpCtl.SPEED_SP`. FBs inside subapplications or composites use the full path, e.g. `RES0.Line1.Pump.START`.
- Values travel as IEC 61131-3 literals: `TRUE`, `42`, `3.5`, `'text'` (with `$` escapes), typed literals such as `REAL#2.5`, based integers such as `16#FF`, and durations such as `T#1s500ms` (read as milliseconds).
- **Client** operations: **Read** (creates a watch on each pin once, then `READ Watches`), **Write** (`WRITE` with `<Connection Source="value" Destination="FB.Pin"/>`, optionally forced or unforced), **Trigger event** (`WRITE $e` to an event input), **Query FBs** (`QUERY FB`, lists FB instances of a resource or the resources of the device), and **Raw** to send any XML command. A runtime that closes the connection after each reply is reconnected automatically, and watches lost after a restart or redeploy are recreated.
- **Network links** read pins through watches and, for *Read + write* points, write local changes back with `WRITE`, so an HMI or simulator tag can drive an FB input.
- **Simulated device**: each tag is one pin. It answers `WRITE` (including forcing and event triggers: an event input tag counts triggers, a Bool tag toggles), `CREATE`/`DELETE Watch`, `READ Watches` in the 4diac FORTE format, `QUERY FB`, and START/STOP/RESET as no-ops. Errors use the standard reasons: `NO_SUCH_OBJECT`, `INVALID_DST`, `UNSUPPORTED_TYPE`, `INVALID_OPERATION` (tag not Writeable) and `UNSUPPORTED_CMD` (CREATE FB and other deployment commands).
- **EcoStruxure Automation Expert**: Schneider Electric doesn't publicly document whether the EcoRT/soft dPAC runtime accepts these standard management commands from third-party tools. Point the client at the runtime's management port and use **Query FBs** or **Raw** to check. If it refuses them, expose the pins over EAE's OPC UA server and use the OPC UA client instead.

## MTConnect

An MTConnect agent (HTTP, port 5000) for a simulated machine tool.

- Tag addresses are data items in a component tree: `Axes/Linear[X]/Xact:POSITION.ACTUAL`, `Controller/Path/execution:EXECUTION`, `Controller/system:SYSTEM`. The category (sample, event or condition) and default units come from the type, and can be overridden with `:SAMPLE`, `:EVENT` or `:CONDITION`.
- `probe`, `current` (with `at`), `sample` (with `from` and `count`) and `assets`, with or without the device name in the URL, and `path` filters evaluated as real XPath over the probe document.
- Every value change becomes a numbered observation in a circular buffer (unchanged values are skipped unless configured). The agent reports `firstSequence`, `lastSequence` and `nextSequence`, and returns MTConnect errors such as `OUT_OF_RANGE`, `INVALID_XPATH` and `NO_DEVICE`.
- XML by default, or JSON (the reference agent's JSON version 2 layout) with `Accept: application/json` or `?format=json`; the device's default format is a setting.
- Streaming (`interval`) isn't supported; clients poll `current` or `sample`.

## Scripted device

A text request/reply device over TCP, UDP or a serial port for instruments, scales, barcode readers and legacy ASCII protocols. Behaviour comes from rules in the device settings, one per line:

```
*IDN?                      => ProtoSim,Virtual Instrument,SN0001,1.0
MEAS:TEMP?                 => {Temperature:F2}
/SOUR:VOLT (?<v>[-0-9.]+)/ => {Setpoint=$v}OK
OUTP?                      => {Output:1/0}
```

- Plain patterns match the whole request; `/regex/` patterns capture groups for `{$1}` / `{$name}`.
- `{Tag}` / `{Tag:format}` insert tag values, `{Tag=$1}` writes them, `{now:HH:mm:ss}` inserts the time; `\r \n \t \xHH` escapes.
- Framing by CR, LF, any newline, a custom terminator or a silent gap; a reply terminator, optional echo, unknown-command and error replies.
- A greeting on connect and a periodic message (e.g. a scale streaming weight) for unsolicited output.

## Sparkplug B

A Sparkplug B edge node (`spBv1.0/{group}/.../{edge node}`) that can run its own MQTT broker or connect to an external one.

- Tag addresses are metric names: `Inputs/Temperature` for an edge node metric, `Pump1:Speed` for a metric of device `Pump1`.
- NBIRTH/DBIRTH on connect, NDEATH with `bdSeq` as the MQTT will, report-by-exception NDATA/DDATA with `seq`, optional aliases.
- NCMD/DCMD write metrics; `Node Control/Rebirth` and tag changes trigger rebirths; optional primary host STATE awareness.
- Payloads are encoded with a small built-in protobuf codec (no generated code).

## Architecture

```
src/
  ProtoSim.Core                 Protocol-agnostic: plugin contracts, data model, register codec,
                                simulation engine, traffic log, statistics, fault settings, project format
  ProtoSim.Protocols.ModbusTcp  Modbus TCP, RTU (serial) and RTU-over-TCP plugins: data model, request handler, servers
  ProtoSim.Protocols.Modicon    Emulated Modicon M580: Control Expert XEF/ZEF import, IEC 61131-3 ST runtime, UMAS on Modbus TCP
  ProtoSim.Protocols.OpcUa      OPC UA plugin: variable model, node manager, server
  ProtoSim.Protocols.Rest       REST API plugin: loopback HTTP/1.1 server, OAuth 2.0 client credentials,
                                tag endpoints, JSON document database
  ProtoSim.Protocols.Bacnet     BACnet/IP plugin: object model, priority arrays, COV, on the BACnet NuGet stack
  ProtoSim.Protocols.Dnp3       DNP3 TCP outstation/master plugin on the dnp3 NuGet package
  ProtoSim.Protocols.Mqtt       MQTT broker and client plugin on MQTTnet
  ProtoSim.Protocols.MTConnect  MTConnect agent plugin: HTTP server, component tree, observation buffer, XPath filters
  ProtoSim.Protocols.Script     Scripted device plugin: rule engine and templates over TCP, UDP or serial
  ProtoSim.Protocols.Snmp       SNMP agent plugin: MIB view of system group and tag OIDs, v1/v2c requests, traps
  ProtoSim.Protocols.SparkplugB Sparkplug B plugin: protobuf payload codec, edge node over MQTTnet, embedded broker
  ProtoSim.App                  Avalonia UI (MVVM); knows protocols only through IProtocolPlugin
  ProtoSim.Runtime              A project running without UI (devices, clients, links, logic, autosave), for the server
  ProtoSim.Server               protosim-server: headless service with the HTTPS configuration API
  ProtoSim.Remote.Contracts     Configuration API messages and client (with certificate pinning), shared by the server and the desktop app
tests/
  ModbusTcp.Tests               Codec, addressing, request handler, RTU framing/CRC, loopback tests, the Modbus TCP client and Writeable tags
  Modicon.Tests                 ST runtime, XEF import, the M580 over Modbus TCP, and UMAS requests
  OpcUa.Tests                   Variable model and loopback tests with the OPC UA client (browse, read, write, subscribe, security, login, Writeable)
  Rest.Tests                    Token, auth, tag, CRUD/query, persistence/export and loopback HTTP tests
  Bacnet.Tests                  Address rules and loopback tests with a BACnet client (discovery, reads, commands, COV, DCC, faults)
  MTConnect.Tests               Address rules and HTTP tests for probe, current, sample, XPath, buffer wrap, errors and faults
  Core.Tests                    Recording, replay, scenarios, and the logic engine (blocks, timers, feedback, PID, cross-device tags)
  Script.Tests                  Rule parsing, templates, writes, framing, and TCP/UDP request/reply, greeting and periodic output
  Snmp.Tests                    OID/syntax rules, Get/GetNext/GetBulk/Set semantics, communities, faults, UDP and traps
  SparkplugB.Tests              Payload codec, addressing, and births/data/commands/STATE against the embedded broker
  Server.Tests                  Headless runtime (save/reopen, auto start, settings), token, certificate pinning, addresses
```

The UI never references protocol types. Everything it shows comes from these Core abstractions:

- `IProtocolPlugin`: the protocol's entry point. It creates settings, data models and servers.
- `IDeviceDataModel`: the device memory. Register protocols expose `IDataArea` tables, which the UI shows as the Data tab. Node-based protocols such as OPC UA expose no tables and work through tags only.
- `ITagBinding`: a typed value at a protocol-specific address, which the simulation engine drives. It is disposed when a tag is removed, so node-based protocols can delete the node.
- `IProtocolServer`: the running simulated device.
- `IProtocolClient` (optional): a client session. A plugin opts in by returning client settings and request types; `ClientResultRow.Typed` carries the value copied into mapped tags.
- `ITagBinding.RemoteWritable`: the tag's Writeable box. Protocols check it (or `RemoteWriteGuard` for values shared by several tags) before applying a client write.
- Settings and request objects are plain classes. A reflection-based property grid edits them (using `[Display]`, `[Range]` and `[Browsable(false)]` attributes), and they are saved as JSON. **A new protocol needs no UI code.**

## Adding a protocol

1. Create a class library that references `ProtoSim.Core`.
2. Implement `IProtocolPlugin`, plus `IDeviceDataModel` and `IProtocolServer`. `RegisterCodec`, `TrafficLog`, `ServerStatistics` and `FaultSettings` can be reused.
3. Either drop the built DLL into a `Plugins` folder next to `ProtoSim.exe` (it is discovered at startup), or register the plugin in `App.xaml.cs` as is done for the built-in plugins.

Natural next protocols: MTConnect streaming and assets, and IEC 61850.

## License

ProtoSim is released under the ProtoSim Source-Available License. See [LICENSE.txt](LICENSE.txt).

DNP3 support depends on `dnp3/1.8.0`, which is licensed separately by Step Function I/O for non-commercial, non-production use. Commercial or production use requires a commercial agreement with Step Function I/O. Third-party notices are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), [THIRD-PARTY-DNP3-LICENSE.txt](THIRD-PARTY-DNP3-LICENSE.txt), and [COMMERCIAL-LICENSE.md](COMMERCIAL-LICENSE.md).
