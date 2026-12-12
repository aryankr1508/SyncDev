# SyncDev Project State (LLM-Readable Context Ledger)

> **Purpose:** Compact, factual source of truth for any AI agent or engineer resuming work on SyncDev. Record only verified files, symbols, contracts, decisions, and test results. Never store secrets or credentials here.

---

## 1. Status

- **Current Phase:** Phase 3 — Cutover (**COMPLETE**)
- **Active Branch:** `Aryan/dotnet10-platform`
- **Production Stack:** Unified .NET 10 platform (`SyncDev.Gateway` serving the Vite-built React SPA from `wwwroot`, SignalR `/hubs/room`, REST APIs, `SyncDev.Execution` gRPC + Piston, `SyncDev.Integrations` / `Intelligence` / `Knowledge` via Kafka/Redpanda). Legacy Node.js backend (`server.js`, `api/`, `server/`, `vercel.json`, backend Jest tests) removed; legacy Vercel project remains idle solely for DNS rollback during one release cycle.
- **Canonical Plan:** [plan.md](plan.md) (SyncDev v3 — .NET 10 Microservices + Kafka/Redpanda + gRPC + SignalR + AI/RAG/MCP; §11 SaaS/Embedded/Self-Hosted architecture)

---

## 2. Architecture Snapshot

- **Runtime & Build:** `.NET SDK 10.0.405`, `SyncDev.slnx`, CPM (`Directory.Packages.props`), lockfiles (`--locked-mode`), strict analyzers (`TreatWarningsAsErrors=true`), Node.js 20 + Vite `6.4.6` + Vitest `3.2.7`.
- **Frontend Delivery:** `index.html` + `vite.config.js` (`jsxInJsPlugin` for `.js` JSX) builds React 17 SPA into `services/SyncDev.Gateway/wwwroot`; `src/socket.js` defaults to `SignalRRoomTransport` (`/hubs/room`), retaining `VercelRoomTransport` only for `REACT_APP_SYNC_TRANSPORT=vercel`.
- **5 .NET 10 Services orchestrated by Aspire (`SyncDev.AppHost`) and Docker Compose (`deploy/compose.yaml`):**
  1. `SyncDev.Gateway` — SPA hosting (`UseDefaultFiles`, `UseStaticFiles`, `/api|/hubs|/mcp` 404 guards, `MapFallbackToFile("index.html")`), SignalR `RoomHub`, `RoomSyncController`, `ExecuteController`, `ReplayController`, `CoreDbContext` (`core` schema), `OutboxRelayHostedService`, `RoomRetentionHostedService`, `ExecutionResultsConsumer`
  2. `SyncDev.Execution` — gRPC (`ExecutionGrpc`: `Run`, `Evaluate`) + `ExecutionDbContext` (`execution` schema) + `PistonExecutionRunner` (12 languages incl. `csharp`, `javascript`, SQLite) + `ExecutionOutboxRelayHostedService`
  3. `SyncDev.Intelligence` — gRPC (`IntelligenceGrpc`) + `/mcp` skeleton
  4. `SyncDev.Knowledge` — gRPC (`KnowledgeGrpc`) skeleton
  5. `SyncDev.Integrations` — Worker + `IntegrationsDbContext` (`integrations` schema) + `PostgresInboxStore` + `RoomEventSmokeConsumer`
- **Production Migrations & Proxy:** `--migrate-only` CLI flag runs EF migrations as one-shot containers before service startup (`Database__MigrateOnStartup=false`); `Gateway` supports `ReverseProxy:KnownProxies` and `ReverseProxy:KnownNetworks` for Caddy forwarding.

---

## 3. File Map

- **Frontend & Build Config:** `index.html`, `vite.config.js`, `package.json`, `package-lock.json`, `tailwind.config.js`, `postcss.config.js`, `src/setupTests.js`, `src/Actions.js`, `src/socket.js`, `src/utils/signalrRoomTransport.js` (+ `.test.js`)
- **Tooling, Containers & CI:** `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`, `.dockerignore`, `.github/workflows/ci.yml` (`npm ci` + `npm run verify` + `dotnet restore/build/test` + `docker compose config`)
- **Deployment (`deploy/`):** `deploy/compose.yaml`, `deploy/Caddyfile`, `deploy/.env.example`, `deploy/README.md`, `deploy/azure/main.bicep`, `services/*/Dockerfile` (5 multi-stage Dockerfiles)
- **Shared Libraries (`shared/`):** `SyncDev.Domain.Primitives`, `SyncDev.Contracts`, `SyncDev.Messaging` (`KafkaMessageBus` idempotent `Dispose`, `KafkaConsumerHostedService` backoff + `.dlq`, `InMemoryMessageBus`, `IInboxStore`), `SyncDev.ServiceDefaults`
- **Tests (`tests/` & `src/`):**
  - `src/**/*.test.js` — 16 Vitest files (61 tests incl. `signalrRoomTransport.test.js`)
  - `tests/SyncDev.UnitTests/` — 37 unit & `WebApplicationFactory` contract/SPA tests
  - `tests/SyncDev.IntegrationTests/` — 4 Testcontainers Postgres + Redpanda tests

---

## 4. Architecture Decision Records (ADRs)

| ID | Decision | Alternatives Considered | Why Chosen | Files |
| :--- | :--- | :--- | :--- | :--- |
| **ADR-001..017** | *(Phases 0–2: 5-service boundaries, Kafka+Outbox+Inbox, gRPC sync, schema-per-service Postgres, Piston isolation, SHA-256 server evals, fresh `core` schema, inherited security fixes, trusted `ForwardedHeaders`, per-member `RoomHub` state)* | — | — | `plan.md`, `RoomSyncService.cs`, `RoomHub.cs` |
| **ADR-018** | Migrate CRA (`react-scripts`) to **Vite 6** + **Vitest 3** compiling directly into `SyncDev.Gateway/wwwroot`, with explicit 404 guards on `/api`, `/hubs`, `/mcp` | Separate Nginx/CDN frontend container; upgrading to React 18+ simultaneously | Eliminates Node server & dual-origin CORS while keeping React 17 JSX `.js` files intact; prevents SPA fallback HTML on missing API/Hub routes | `vite.config.js`, `Program.cs`, `GatewaySmokeEndpointTests.cs` |
| **ADR-019** | Single-VM **Caddy + Docker Compose** (`pgvector/pgvector:pg17`, `redpanda:v24.3.1`, `piston`, `ollama:0.6.8`) targeting Oracle Always Free ARM (`$0/month`), one-shot `--migrate-only` jobs, and Azure Container Apps Bicep starter (`deploy/azure/main.bicep`) | Running production on multiple paid PaaS instances; running `MigrateAsync()` at web container startup | Meets `$0/month` self-hosted target with TLS + network isolation while keeping multi-replica startup race-free and Azure demo ready | `deploy/compose.yaml`, `deploy/Caddyfile`, `deploy/azure/main.bicep`, `services/*/Program.cs` |

---

## 5. Active Contracts & Limits

- **Gateway SPA & REST:** `MapFallbackToFile("index.html")`; `404` on `/api/{**catchAll}`, `/hubs/{**catchAll}`, `/mcp/{**catchAll}`; `/api/room-sync` (13 actions + `?health=1`); `POST /api/execute`; `POST /api/rooms/{roomId}/evaluate`; `GET /api/rooms/{roomId}/replay`
- **SignalR (`/hubs/room`):** `JoinRoom`, `SendCodeChange`, `SendSessionCommand`, `Heartbeat`; events: `joined`, `disconnected`, `code-change`, `session-state`, `room-error`, `execution-completed`
- **Execution gRPC (`ExecutionGrpc`):** `Run`, `Evaluate` (12 languages via Piston, 50 KB cap, SHA-256 code/test hashes)
- **Database Schemas:** `core`, `execution`, `integrations` (migrated explicitly via `--migrate-only` in production)

---

## 6. Security & Mode Invariants

1. **Hidden tests (`is_hidden = true`)** never reach non-hosts via REST, SignalR, evaluation responses, LLM prompts, RAG chunks, MCP tools, Kafka payloads, or logs.
2. **Active session & policy enforcement:** `join` rejects mismatched tokens on active `clientId` (`409`); `run`/`test-run`/`evaluate` cannot mutate code in `host-only` rooms for non-hosts (`403`); `restore` rejects metadata-only events (`400`).
3. **Only Caddy/Gateway is public:** Postgres, Redpanda, Piston (`--privileged` on its isolated container only), Ollama, and internal .NET services stay on `syncdev_internal`; `KnownProxies`/`KnownNetworks` restricts forwarded header trust.
4. **No secrets in repo:** `.dockerignore` and `.gitignore` exclude `.env`, `.env.*` (except `.env.example`), `wwwroot/`, and local `deep-research-report.md`.

---

## 7. Verification & Caveats

- **`npm run verify` (`vitest run && vite build`):** **PASS** (`16 test files, 61 passed`; built 497 modules into `services/SyncDev.Gateway/wwwroot`).
- **`dotnet build SyncDev.slnx --no-restore -c Release --disable-build-servers`:** **PASS** (12 projects, 0 Warnings, 0 Errors).
- **`dotnet test SyncDev.slnx --no-build -c Release --filter "Category!=Integration"`:** **PASS** (`37 passed, 0 failed, 0 skipped`).
- **`dotnet test SyncDev.slnx --no-build -c Release --filter "Category=Integration"`:** **PASS** (`4 passed, 0 failed` — Testcontainers Postgres + Redpanda).
- **`docker compose -f deploy/compose.yaml config --quiet`:** **PASS** (exit code 0).
- **Environment Caveats:** `docker.exe` lives at `C:\Program Files\Docker\Docker\resources\bin\docker.exe`; VM provisioning/DNS switch and full Docker image build are validated locally via Compose config rather than a live cloud VM in CI.

---

## 8. Next Step

Begin **Phase 4 — Product Core**:
- Add ASP.NET Identity + OIDC accounts (GitHub/Google/local dev), Workspaces & multi-tenant ownership (`workspace_id` + EF global query filters), SaaS plan limits (`plan` tier enforcement per §11), Problem Library (`problems`, `problem_files`, `problem_tests` including visible/hidden), Replay Scrubber UI + checkpoints, Razor HTML/PDF session reports with expiring signed share links (`CryptographicOperations.FixedTimeEquals`), and manual host scorecards.
