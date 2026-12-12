# SyncDev Production Deployment

## Target 1: Single-VM Self-Hosted ($0/month on Oracle Cloud Always Free ARM)

The `deploy/compose.yaml` stack runs Caddy (TLS termination + security headers), `pgvector/pgvector:pg17`, `redpanda:v24.3.1`, pinned `piston` (`--privileged` sandbox only), `ollama:0.6.8` (embeddings only in low-memory/CPU cloud VMs; chat routes through workspace/personal BYO keys), dedicated `--migrate-only` init jobs, and all five .NET 10 services on an internal Docker bridge (`syncdev_internal`). Only Caddy exposes ports `80` and `443`.

### Setup

1. Provision an ARM64 VM (Oracle Cloud Always Free Ampere A1: 4 OCPU / 24 GB RAM) and open ports `80` and `443` in the firewall/security list.
2. Point your DNS `A` record to the VM's public IP.
3. Configure secrets outside Git:

```bash
cp deploy/.env.example deploy/.env
# Edit deploy/.env with SYNCDEV_DOMAIN and a strong POSTGRES_PASSWORD
```

4. Build, migrate, and launch:

```bash
docker compose -f deploy/compose.yaml --env-file deploy/.env up -d --build
```

5. Install Piston runtimes (`python`, `node`, `gcc`, `g++`, `openjdk`, `dotnet`) and pull the embedding model once:

```bash
docker compose -f deploy/compose.yaml exec ollama ollama pull nomic-embed-text
```

6. Verify health:

```bash
curl -fsS "https://<SYNCDEV_DOMAIN>/api/platform/health"
curl -fsS "https://<SYNCDEV_DOMAIN>/api/room-sync?health=1"
```

### Rollback Posture

Keep the prior Vercel deployment idle (without deleting it) for one release cycle after switching DNS, so rolling back only requires repointing DNS if an edge case appears during cutover.

## Target 2: Azure Container Apps Enterprise Demo

`deploy/azure/main.bicep` provisions Log Analytics, Container Apps Environment, internal gRPC `syncdev-execution`, and external `syncdev-gateway` with secret references for PostgreSQL and Event Hubs/Kafka. Expandable to all five services and Key Vault in Phase 8.
