# SyncDev project context and operations runbook

This file is the canonical handoff for developers and coding agents working in this repository. Read it before changing application behavior, infrastructure, CI/CD, or credentials. Also read `projectstate.md` before starting any phase or cross-service change.

## Security rule

Never commit passwords, access tokens, API secret values, database passwords, `.env` files, CLI authentication files, or copied dashboard credentials. This repository contains the names and locations of required secrets, not their values. Retrieve values from the owning service or Aryan's password manager. If a value is exposed in a terminal transcript, issue, chat, commit, or build log, rotate it immediately.

Only environment variables prefixed with `REACT_APP_` may be exposed to the browser bundle. Database credentials, provider keys, PAT hashes, and internal service settings must remain server-only.

## Ownership and canonical resources

- Owner/GitHub account: `aryankr1508`
- Repository: `https://github.com/aryankr1508/SyncDev`
- Production branch: `master`
- Deployment targets:
  - **Self-hosted VM (`$0/month`):** `deploy/compose.yaml` + Caddy TLS (`deploy/Caddyfile`) running the five .NET 10 services, `pgvector/pgvector:pg17`, `redpandadata/redpanda:v24.3.1`, pinned Piston sandbox (`--privileged` on its isolated container only), and Ollama (`0.6.8`).
  - **Enterprise Azure Container Apps demo:** `deploy/azure/main.bicep`.
  - **Legacy rollback reference:** Vercel project `syncdev-editor` (`team_IK6kA1dRODHNNYq1gX6v1Xtv` / `prj_O5Gyne5bXyfHb4nZlxISDLEGyfjf`) & Supabase `rprlvvqvssroladvokem` retained idle only during the Phase 3 rollback window.

## Product and architecture

SyncDev is a real-time collaborative code editor and replayable engineering room built with React 19 (Vite + Tailwind CSS + Radix UI + Lucide + CodeMirror 6 + `i18next`) served from an ASP.NET Core 10 microservices backend (including Razor-rendered public status and shareable report pages) with Aspire orchestration, EF Core 10 (PostgreSQL), SignalR, gRPC, and Kafka/Redpanda.

Room-mode UX copy and workflows are centralized in `src/session/modes.js`. Keep the creation preview, workspace header, evidence drawer, evaluation labels, and report outcome driven by that configuration rather than duplicating mode-specific conditionals across components.

Runtime flow:

1. Vite builds the React SPA (`npm run build`) into `services/SyncDev.Gateway/wwwroot`.
2. `src/socket.js` defaults to `SignalRRoomTransport` (`src/utils/signalrRoomTransport.js`) over `/hubs/room` (retaining `VercelRoomTransport` only as an explicit HTTP fallback against `/api/room-sync` when `REACT_APP_SYNC_TRANSPORT=vercel`).
3. `SyncDev.Gateway` serves the SPA, REST room/replay APIs (`/api/room-sync`, `/api/execute`, `/api/rooms/{roomId}/evaluate`, `/api/rooms/{roomId}/replay`, and Copilot chat including the streaming `/api/rooms/{roomId}/copilot/chat/stream` SSE endpoint), and SignalR `RoomHub`, backed by PostgreSQL (`core` schema via `CoreDbContext`).
4. `SyncDev.Execution` runs server-side code execution and verified evaluation over gRPC (`ExecutionGrpc`) using a dedicated Piston container for Python, Java, C, C++, C#, JavaScript, TypeScript, Go, Rust, PHP, Ruby, and SQLite SQL (JavaScript also supports fast in-browser execution in a Web Worker, labeled client-side). Results are persisted with SHA-256 code/test hashes in the `execution` schema (`ExecutionDbContext`) and published via transactional outbox.
5. `SyncDev.Integrations`, `SyncDev.Intelligence`, and `SyncDev.Knowledge` communicate via Protobuf events (`SyncDev.Contracts` / `SyncDev.Messaging`) over Redpanda/Kafka (or `InMemory` in Aspire `lite` profile / unit tests) with PostgreSQL transactional inboxes (`IInboxStore`).

Important synchronization timings and limits:

- Client heartbeat interval: 12 seconds
- Code update debounce: 180 milliseconds
- Presence TTL: 30 seconds
- Room ID: 128 characters maximum
- Username: 32 characters maximum
- Client ID: 100 characters maximum
- Persisted code: 500,000 characters maximum
- Replay snapshot: 100,000 characters maximum
- API event response: latest 80 events
- Database event retention: latest 120 events per room (enforced via PostgreSQL trigger)
- Evaluation cases: 40 maximum per room
- Room evidence retention: 7 days from latest activity

## Development bootstrap

Use Node.js 20 and .NET SDK 10.0 (`global.json`).

```bash
git clone https://github.com/aryankr1508/SyncDev.git
cd SyncDev
npm ci
npm run verify
dotnet restore SyncDev.slnx --locked-mode
dotnet test SyncDev.slnx -c Release --filter "Category!=Integration"
```

Run the full distributed stack with Aspire (Docker Desktop running):

```bash
dotnet run --project SyncDev.AppHost
# Or low-RAM mode (InMemory messaging, no Ollama):
dotnet run --project SyncDev.AppHost -- --AppHost:Profile=lite
```

For fast UI iteration alongside Gateway:

```bash
npm start   # Vite dev server on :3000 proxying /api, /hubs, /mcp to localhost:5001
```

## Database migrations and production deployment

- Production builds disable automatic startup migrations (`Database__MigrateOnStartup=false`) and execute dedicated one-shot migration containers/commands before application replicas start:
  - `dotnet SyncDev.Gateway.dll --migrate-only` (`core` schema)
  - `dotnet SyncDev.Execution.dll --migrate-only` (`execution` schema)
  - `dotnet SyncDev.Integrations.dll --migrate-only` (`integrations` schema)
- `SyncDev.Gateway` supports `ReverseProxy:KnownProxies` and `ReverseProxy:KnownNetworks` so Caddy's `X-Forwarded-For` / `X-Forwarded-Proto` headers are trusted only from configured proxy addresses/CIDRs.
- GitHub Actions runs on pushes and pull requests targeting `master` (`npm ci`, `npm run verify`, `dotnet restore --locked-mode`, `dotnet build -c Release`, `dotnet test --filter "Category!=Integration"`, and `docker compose -f deploy/compose.yaml config --quiet`).

## Change-safety rules

- Preserve unrelated local or untracked files. In particular, `deep-research-report.md` may exist locally and is not part of application changes unless explicitly requested.
- Never use `git add -A` when unrelated work is present; stage explicit paths.
- Use an `Aryan/<description>` branch, run `npm run verify` and `dotnet test`, push, and open a draft pull request. Preserve the capital `A`; do not create `agent/*` or `codex/*` working branches.
- Do not weaken PostgreSQL schema isolation, hidden-test redaction, constant-time token comparison, or Piston container boundaries.
- Do not rewrite Git history or rotate/delete infrastructure without explicit authorization.
- Keep `projectstate.md` updated at the end of every phase or schema/contract change.
