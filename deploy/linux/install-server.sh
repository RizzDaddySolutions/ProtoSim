#!/usr/bin/env bash
# Installs (or updates) protosim-server as a systemd service.
#   sudo ./install-server.sh /path/to/protosim-server [/path/to/protosim.service]
# Set PROTOSIM_SHOW_TOKEN=0 to leave the access token out of the output (the deploy workflow does, so it
# never lands in CI logs).
# Build the executable first, e.g. on any machine with the .NET 10 SDK:
#   dotnet publish src/ProtoSim.Server -c Release -r linux-x64 -o publish/server     (or linux-arm64)
set -euo pipefail

BINARY="${1:-./protosim-server}"
UNIT="${2:-}"
SHOW_TOKEN="${PROTOSIM_SHOW_TOKEN:-1}"
PORT="${PROTOSIM_PORT:-5880}"
HERE="$(cd "$(dirname "$0")" && pwd)"
UNIT="${UNIT:-$HERE/protosim.service}"

if [[ $EUID -ne 0 ]]; then echo "Run with sudo." >&2; exit 1; fi
if [[ ! -f "$BINARY" ]]; then echo "No executable at $BINARY" >&2; exit 1; fi

id protosim &>/dev/null || useradd --system --home-dir /var/lib/protosim --shell /usr/sbin/nologin protosim
install -d -m 0755 /opt/protosim
install -m 0755 "$BINARY" /opt/protosim/protosim-server
install -d -m 0700 -o protosim -g protosim /var/lib/protosim
install -m 0644 "$UNIT" /etc/systemd/system/protosim.service

# First run creates server.json (access token) and the HTTPS certificate as the service user.
sudo -u protosim PROTOSIM_HOME=/var/lib/protosim /opt/protosim/protosim-server info >/dev/null
if [[ "$PORT" != "5880" ]]; then
  sudo -u protosim python3 - "$PORT" <<'PY' || true
import json, sys
p = "/var/lib/protosim/server.json"
c = json.load(open(p)); c["Port"] = int(sys.argv[1]); json.dump(c, open(p, "w"), indent=2)
PY
fi

if command -v ufw &>/dev/null && ufw status | grep -q "Status: active"; then
  ufw allow "$PORT/tcp" comment "ProtoSim server" >/dev/null
  echo "Opened TCP $PORT in ufw (also open the ports your simulated devices use, e.g. 502 for Modbus)."
elif command -v firewall-cmd &>/dev/null && firewall-cmd --state &>/dev/null; then
  firewall-cmd --permanent --add-port="$PORT/tcp" >/dev/null && firewall-cmd --reload >/dev/null
  echo "Opened TCP $PORT in firewalld (also open the ports your simulated devices use, e.g. 502 for Modbus)."
fi

systemctl daemon-reload
systemctl enable protosim >/dev/null
systemctl restart protosim
sleep 2
systemctl --no-pager --lines=0 status protosim || true
echo
if [[ "$SHOW_TOKEN" == "0" ]]; then
  sudo -u protosim PROTOSIM_HOME=/var/lib/protosim /opt/protosim/protosim-server info | grep -v "Access token"
  echo "  Access token: hidden; on the server run: sudo -u protosim PROTOSIM_HOME=/var/lib/protosim /opt/protosim/protosim-server info"
else
  sudo -u protosim PROTOSIM_HOME=/var/lib/protosim /opt/protosim/protosim-server info
  echo
  echo "Enter the address and token above in ProtoSim (File > Connect to server…), and check the certificate fingerprint when it asks."
fi
systemctl is-active --quiet protosim
