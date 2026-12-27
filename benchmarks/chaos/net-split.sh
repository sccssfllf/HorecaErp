#!/usr/bin/env bash
# ==============================================================================
# Linux Chaos Script: Network Partitioning (iptables) and Latency Emulation (tc netem)
# For Vagrant / Docker Linux experimental nodes (Chapter 4)
# ==============================================================================

set -euo pipefail

SERVER_IP="172.28.1.10"
PARTITION_TIME=10

echo "[CHAOS] Isolating client node from Server IP: ${SERVER_IP}..."

# Scenario 1: Total network split
iptables -A INPUT -s "${SERVER_IP}" -j DROP
iptables -A OUTPUT -d "${SERVER_IP}" -j DROP
echo "[CHAOS] Network partition ACTIVE. Dropping all packets to/from server for ${PARTITION_TIME} seconds."

sleep "${PARTITION_TIME}"

# Scenario 2: Restore connectivity
echo "[CHAOS] Restoring network connectivity..."
iptables -D INPUT -s "${SERVER_IP}" -j DROP || true
iptables -D OUTPUT -d "${SERVER_IP}" -j DROP || true
echo "[CHAOS] Connectivity restored. Verifying CRDT sync..."

# Scenario 3: Emulate jitter and packet drop
echo "[CHAOS] Applying 250ms latency with 50ms jitter and 5% packet loss on eth0..."
tc qdisc add dev eth0 root netem delay 250ms 50ms loss 5% || true
sleep 5
tc qdisc del dev eth0 root netem || true

echo "[CHAOS] Chaos experiment complete."
