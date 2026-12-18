# Running ProtoSim headless

ProtoSim can run without a screen on a server, as a background service, and be configured from another computer:

- **`protosim-server`** (`src/ProtoSim.Server`) runs a ProtoSim project (devices, network links and logic) and serves a configuration API over HTTPS. Legacy client-session definitions in project files are preserved but not executed. It runs as a systemd service on Linux, as a Windows service, or in a terminal.
- **The ProtoSim desktop app** connects to the server with **File > Connect to server…**. The window stays exactly the same, but now shows the server's project: values, traffic, connections and statistics update live, and every supported edit (devices, tags, settings, faults, scenarios, network links, logic) is sent to the server within a second. Start, Stop, Simulation, value writes and Run go to the server too. Nothing runs on the Mac while connected.

While connected, **File > Open** uploads a project file to the server, **File > New** clears the server's project, and **File > Save As** keeps a copy on the Mac. **File > Disconnect from server** returns to local mode; the app reconnects to the last server when it starts. The server writes every change back to its project file within a couple of seconds, so a restart picks up where it left off, including the values of tags that aren't simulated.

## 1. Install the server (Linux, systemd)

### Automatic: build from source on the host

Every merge to `master` runs `.github/workflows/server-release.yml` to build and test the server; it does not publish server binaries. The host checks for source changes every 2 minutes and builds the server locally, restoring its dependencies from NuGet. No compiled server bundle is downloaded from GitHub.

Install it on the host with sudo (or rerun this command on an existing installation to switch from release downloads to local source builds):

```bash
curl -fsSL https://raw.githubusercontent.com/RizzDaddySolutions/ProtoSim/master/deploy/linux/setup-auto-update.sh | sudo bash
```

This installs `/usr/local/sbin/protosim-update` and a `protosim-update.timer`, builds and installs the current source, and prints the connection details (address, certificate fingerprint, access token). Future source updates are built on the host; the project, token and certificate stay in place.

The host needs Git, the .NET 10 SDK, outbound HTTPS access to GitHub and NuGet, and systemd.

- Follow updates: `journalctl -u protosim-update -f`
- Build/install the latest source now: `sudo protosim-update` (`--force` rebuilds the current commit)
- Stop automatic updates: `sudo systemctl disable --now protosim-update.timer`

### Manual

On the host or another computer with the .NET 10 SDK, build the server for the target CPU. Dependencies, including DNP3, are restored from NuGet during the local build:

```bash
dotnet publish src/ProtoSim.Server -c Release -r linux-x64 -o publish/server      # or linux-arm64
```

Copy `publish/server/protosim-server` and the `deploy/linux` folder to the server, then:

```bash
sudo ./deploy/linux/install-server.sh ./protosim-server
```

### What the install does

The install creates a `protosim` system user, puts the executable in `/opt/protosim` and its data in `/var/lib/protosim`, and installs and starts the `protosim` service. It opens TCP 5880 if ufw or firewalld is active, and then prints the connection details:

```
ProtoSim server 1.5.0
  Home folder:  /var/lib/protosim
  Project:      /var/lib/protosim/project.psim
  Address:      https://scada-simulator.attlocal.net:5880
  Certificate:  SHA-256 29:C5:D6:...:C3:43
  Access token: a5RLtRN-...
```

To show them again:

```bash
sudo -u protosim PROTOSIM_HOME=/var/lib/protosim /opt/protosim/protosim-server info
```

Useful commands: `systemctl status protosim`, `journalctl -u protosim -f`, `sudo systemctl restart protosim`.

Also open the simulated devices' own ports in the firewall, such as 502 for Modbus TCP and 4840 for OPC UA. The service may bind ports below 1024.

### Other ways to run it

- In a terminal: `protosim-server --home ./sim-data` (any OS). Without `--home` or `PROTOSIM_HOME`, the data goes to a per-user folder.
- Windows service: `sc.exe create ProtoSim binPath= "C:\ProtoSim\protosim-server.exe --home C:\ProtoSimData" start= auto`.

## 2. Install ProtoSim on the Mac

On the Mac, with the .NET 10 SDK installed (`brew install dotnet` or the installer from Microsoft):

```bash
./deploy/macos/package-app.sh          # Apple silicon; use osx-x64 for an Intel Mac
```

Drag `publish/ProtoSim.app` to Applications (replace the old ProtoSim Remote.app if you built it). The script signs the app ad hoc so it runs on this Mac; sign it with a Developer ID to hand it to others.

For a quick try without packaging: `dotnet run --project src/ProtoSim.App`.

## 3. Connect

1. Open ProtoSim, choose **File > Connect to server…** and enter the server (`scada-simulator.attlocal.net`; the port defaults to 5880) and the access token.
2. On the first connection the app shows the server certificate's SHA-256 fingerprint. Compare it with the `Certificate:` line from `protosim-server info` and choose **It matches: trust and connect**.
3. The app remembers the server. The token goes in the macOS Keychain (service "ProtoSim server"). The fingerprint is pinned, so any other certificate is refused with a warning.

## Security

- All API calls need the access token (`Authorization: Bearer ...`). Wrong tokens are logged and answered slowly.
- Traffic is encrypted with the server's own self-signed certificate (10 years, ECDSA P-256), which clients pin by fingerprint, so no certificate authority is needed.
- `server.json` (with the token) and `server.pfx` (with the private key) can be read only by the service user.
- To revoke access, run `protosim-server new-token` as the service user and restart the service. To replace the certificate, delete `server.pfx` and restart; clients then ask to trust the new fingerprint.
- `"Listen": "127.0.0.1"` in `server.json` limits the API to the server itself (e.g. behind an SSH tunnel). `"DisableHttps": true` serves plain HTTP for use behind a TLS proxy only.

## server.json

| Setting | Default | Meaning |
|---|---|---|
| `Port` | `5880` | TCP port of the configuration API |
| `Listen` | `*` | Address to listen on (`*` = every interface) |
| `Token` | random | Access token |
| `Project` | `project.psim` | Project file the server runs (relative to the home folder) |
| `Certificate` | `server.pfx` | HTTPS certificate, created on first run |
| `DisableHttps` | `false` | Serve plain HTTP |
| `SimulationEnabled` | `true` | Whether simulated values run (switched with Simulation in the desktop app) |
| `Plugins` | `Plugins` | Folder with extra protocol plugin DLLs |

Restart the service after editing the file.

## API

JSON over HTTPS, camelCase, enums as strings. Every path below is under `/api` and needs the bearer token.

| Method and path | Does |
|---|---|
| `GET /info` | Server name, version, project, counts, simulation and logic state |
| `GET /plugins` | Installed protocols |
| `PUT /simulation` `{enabled}` | Switch simulated values on or off |
| `GET /project` | Download the running project (.psim) |
| `PUT /project` | Replace the running project with the uploaded .psim |
| `POST /project/save` | Write the project file now |
| `GET /devices`, `POST /devices` `{pluginId, name?, sampleTags}` | List or add devices |
| `GET/PATCH/DELETE /devices/{name}` | Details (settings, faults, scenario), change them, or remove the device. `settings` may hold only the properties to change; they apply only while the device is stopped |
| `POST /devices/{name}/start`, `/stop`, `POST /devices/start-all`, `/stop-all` | Run or stop devices |
| `POST /devices/{name}/scenario/run?speed=1`, `/scenario/stop` | Run the device's scenario |
| `GET /devices/{name}/log?after=N` | Traffic log entries after sequence number N |
| `GET/POST /devices/{name}/tags` | List tags with live values, or add one |
| `PUT/DELETE /devices/{name}/tags/{tag}` | Change a tag's definition, or remove it |
| `PUT /devices/{name}/tags/{tag}/value` `{value}` | Write a value |
| `GET /links`, `POST /links/{name}/start`, `/stop` | Network links |
| `POST /logic/run`, `/logic/stop` | Run or stop the logic engine |
| `GET /logic/stats` | Scan rate, cycles, overruns and cycle time |
| `PUT /logic/scan-rate` `{scanMs}` | Change the logic engine's fixed scan interval (1–60000 ms) |
| `GET /logic/export?format=json\|csv\|instances-csv&program=name` | Logic programs and instances as a file (see [logic-programs.md](logic-programs.md)) |
| `POST /logic/import` | Add programs and/or instances from a logic JSON, program CSV or instance CSV body |

Legacy client-session definitions in existing project files are preserved on load/save for compatibility, but the server does not poll, execute, or expose them through an API.

Example:

```bash
curl -k -H "Authorization: Bearer $TOKEN" https://scada-simulator.attlocal.net:5880/api/devices
```

(`-k` skips certificate checks; the desktop app pins the fingerprint instead.)
