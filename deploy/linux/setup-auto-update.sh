#!/usr/bin/env bash
# One-time setup on the simulator host: installs protosim-server and keeps it updated with every merge to master.
#   curl -fsSL https://raw.githubusercontent.com/RizzDaddySolutions/ProtoSim/master/deploy/linux/setup-auto-update.sh | sudo bash
# Every 2 minutes a systemd timer checks the "server-latest" release (built by .github/workflows/server-release.yml)
# and installs a new build when there is one. Nothing needs to reach the host from outside.
set -euo pipefail

REPO="${PROTOSIM_REPO:-RizzDaddySolutions/ProtoSim}"
if [[ $EUID -ne 0 ]]; then echo "Run with sudo." >&2; exit 1; fi
for tool in curl tar sha256sum systemctl; do
  command -v "$tool" >/dev/null || { echo "Missing $tool; install it first." >&2; exit 1; }
done

curl -fsSL "https://raw.githubusercontent.com/$REPO/master/deploy/linux/protosim-update" -o /usr/local/sbin/protosim-update
chmod 0755 /usr/local/sbin/protosim-update

cat > /etc/systemd/system/protosim-update.service <<UNIT
[Unit]
Description=Install the latest ProtoSim server build
After=network-online.target
Wants=network-online.target

[Service]
Type=oneshot
Environment=PROTOSIM_REPO=$REPO
ExecStart=/usr/local/sbin/protosim-update
UNIT

cat > /etc/systemd/system/protosim-update.timer <<'UNIT'
[Unit]
Description=Check for new ProtoSim server builds

[Timer]
OnBootSec=1min
OnUnitActiveSec=2min
RandomizedDelaySec=15s

[Install]
WantedBy=timers.target
UNIT

systemctl daemon-reload
systemctl enable --now protosim-update.timer
echo "Installing the current build..."
PROTOSIM_REPO="$REPO" /usr/local/sbin/protosim-update --force
echo
sudo -u protosim PROTOSIM_HOME=/var/lib/protosim /opt/protosim/protosim-server info
echo
echo "Done. New builds install automatically within a few minutes of each merge."
echo "Follow updates with: journalctl -u protosim-update -f"
