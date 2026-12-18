#!/usr/bin/env bash
# Installs protosim-server and builds source locally when master changes.
#   curl -fsSL https://raw.githubusercontent.com/RizzDaddySolutions/ProtoSim/master/deploy/linux/setup-auto-update.sh | sudo bash
set -euo pipefail

REPO="${PROTOSIM_REPO:-RizzDaddySolutions/ProtoSim}"
SOURCE=/var/lib/protosim-update/source
if [[ $EUID -ne 0 ]]; then echo "Run with sudo." >&2; exit 1; fi
if [[ ! "$REPO" =~ ^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ ]]; then
  echo "Invalid repository name: $REPO" >&2
  exit 1
fi
for tool in git dotnet grep tar systemctl; do
  command -v "$tool" >/dev/null || { echo "Missing $tool; install it first." >&2; exit 1; }
done
if ! dotnet --list-sdks | grep -Eq '^10\.'; then
  echo "The .NET 10 SDK is required to build the server on this host." >&2
  exit 1
fi

mkdir -p "$(dirname "$SOURCE")"
if [[ ! -d "$SOURCE/.git" ]]; then
  git clone --quiet --depth 1 --branch master "https://github.com/$REPO.git" "$SOURCE"
fi
git -C "$SOURCE" fetch --quiet --depth 1 origin "+refs/heads/master:refs/remotes/origin/master"
git -C "$SOURCE" show refs/remotes/origin/master:deploy/linux/protosim-update > /usr/local/sbin/protosim-update
chmod 0755 /usr/local/sbin/protosim-update

cat > /etc/systemd/system/protosim-update.service <<UNIT
[Unit]
Description=Build and install the latest ProtoSim server from source
After=network-online.target
Wants=network-online.target

[Service]
Type=oneshot
Environment=PROTOSIM_REPO=$REPO
Environment=PROTOSIM_SOURCE=$SOURCE
ExecStart=/usr/local/sbin/protosim-update
UNIT

cat > /etc/systemd/system/protosim-update.timer <<'UNIT'
[Unit]
Description=Check for ProtoSim source updates

[Timer]
OnBootSec=1min
OnUnitActiveSec=2min
RandomizedDelaySec=15s

[Install]
WantedBy=timers.target
UNIT

systemctl daemon-reload
systemctl enable --now protosim-update.timer
echo "Building and installing the current source..."
PROTOSIM_REPO="$REPO" PROTOSIM_SOURCE="$SOURCE" /usr/local/sbin/protosim-update --force
echo
sudo -u protosim PROTOSIM_HOME=/var/lib/protosim /opt/protosim/protosim-server info
echo
echo "Done. Source updates are built locally and install automatically within a few minutes."
echo "Follow updates with: journalctl -u protosim-update -f"
