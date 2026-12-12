# SyncDev Project State (LLM-Readable Context Ledger)

> **Purpose:** Compact, factual source of truth for any AI agent or engineer resuming work on SyncDev. Record only verified files, symbols, contracts, decisions, and test results. Never store secrets or credentials here.

---

## 1. Status

- **Current Phase:** Phase 2 — Real-Time + Execution Service (**COMPLETE**)
- **Active Branch:** `Aryan/dotnet10-platform`
- **Production Today:** Legacy Node.js / Vercel / Supabase stack (`master`: [api/room-sync.js](api/room-sync.js), [api/execute.js](api/execute.js), [api/keepalive.js](api/keepalive.js), [server.js](server.js)) still serves until Phase 3 cutover.
- **Canonical Plan:** [plan.md](plan.md) (SyncDev v3 — .NET 10 Microservices + Kafka/Redpanda + gRPC + SignalR + AI/RAG/MCP; §11 SaaS/Embedded/Self-Hosted architecture)

---

## 2. Architecture Snapshot

- **Runtime & Build:** `.NET SDK 10.0.405`, `SyncDev.slnx`, CPM (`Directory.Packages.props`), lockfiles, strict analyzers (`TreatWarningsAsErrors=true`), `.editorconfig`, `dotnet-tools.json` (`dotnet-ef 10.0.16`).
- **5 .NET 10 Services orchestrated by Aspire (`SyncDev.AppHost`, `Aspire.Hosting.Dotnet 17.0.1`):**
  1. `SyncDev.Gateway` — ASP.NET Core 10 MVC + SignalR `RoomHub` (`/hubs/room`) + EF Core 10 (`core` schema) + `RoomSyncController` (`/api/room-sync`) + `ExecuteController` (`POST /api/execute` -> `ExecutionGrpc`) + `ReplayController` (`POST /api/rooms/{roomId}/evaluate`, `GET /api/rooms/{roomId}/replay`) + `ExecutionResultsConsumer` + `OutboxRelayHostedService` + `RoomRetentionHostedService` + YARP + OpenAPI
  2. `SyncDev.Execution` — gRPC (`ExecutionGrpc`: `Run`, `Evaluate`) + EF Core 10 (`execution` schema: `evaluations`, `run_logs`, `inbox_messages`, `outbox_messages`) + `PistonExecutionRunner` (supports `csharp`, `javascript`, `python`, `java`, `c`, `cpp`, `sql`, `go`, `rust`, `php`, `ruby`, `kotlin`) + `ExecutionOutboxRelayHostedService`
  3. `SyncDev.Intelligence` — gRPC (`IntelligenceGrpc`) + `/mcp` skeleton
  4. `SyncDev.Knowledge` — gRPC (`KnowledgeGrpc`) skeleton
  5. `SyncDev.Integrations` — Worker + EF Core 10 (`integrations` schema) + `PostgresInboxStore` + `RoomEventSmokeConsumer`
- **Client Transports (`src/`):** `SignalRRoomTransport` (`src/utils/signalrRoomTransport.js` via `@microsoft/signalr`), `VercelRoomTransport`, `socket.io-client` (`src/socket.js`); `useCodeExecution.js` supports server-verified `POST /api/rooms/{roomId}/evaluate` when `REACT_APP_SYNC_TRANSPORT=signalr`.
- **Aspire Containers (`full` profile):** `pgvector/pgvector:pg17`, `redpandadata/redpanda:v24.3.1`, `ollama/ollama:0.6.8`, `ghcr.io/engineer-man/piston@sha256:2f66b7...` (`--privileged`).

---

## 3. File Map

- **Build, Tooling & CI:** `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`, `dotnet-tools.json`, `SyncDev.slnx`, `.github/workflows/ci.yml`, `.gitignore`
- **Shared Libraries (`shared/`):**
  - `shared/SyncDev.Domain.Primitives/` — `SessionLimits`, `RoomEnums`, `RoomPolicies` (`DefaultAiPolicyForMode`), `SecretHasher`
  - `shared/SyncDev.Contracts/` — Protobuf (`events.proto`, `execution.proto`, `intelligence.proto`, `knowledge.proto`)
  - `shared/SyncDev.Messaging/` — `TopicNames`, `IMessageBus`, `IIntegrationEventConsumer`, `IInboxStore` (`ExecuteInTransactionAsync`), `InMemoryMessageBus`, `KafkaMessageBus`, `KafkaConsumerHostedService` (exponential backoff + `.dlq`), `MessagingServiceCollectionExtensions`
  - `shared/SyncDev.ServiceDefaults/` — `ServiceDefaultsExtensions`, `CorrelationIdMiddleware`
- **Services:**
  - `services/SyncDev.Gateway/` — `Program.cs`, `Data/CoreDbContext.cs` (`InitialCoreSchema`), `Services/` (`RoomSyncService`, `OutboxRelayHostedService`, `RoomRetentionHostedService`), `Hubs/` (`RoomHub`, `RoomConnectionTracker`), `Controllers/` (`PlatformController`, `RoomSyncController`, `ExecuteController`, `ReplayController`), `Consumers/ExecutionResultsConsumer.cs`
  - `services/SyncDev.Execution/` — `Program.cs`, `Data/ExecutionDbContext.cs` (`InitialExecutionSchema`), `Services/` (`PistonExecutionRunner`, `ExecutionGrpcService`, `ExecutionPostgresInboxStore`, `ExecutionOutboxRelayHostedService`)
  - `services/SyncDev.Integrations/` — `Program.cs`, `Data/IntegrationsDbContext.cs` (`InitialIntegrationsSchema`), `PostgresInboxStore`, `RoomEventSmokeConsumer`
  - `services/SyncDev.Intelligence/`, `services/SyncDev.Knowledge/`, `SyncDev.AppHost/`
- **Tests (`tests/`):**
  - `tests/SyncDev.UnitTests/` — `DomainPrimitivesTests`, `InMemoryMessagingTests`, `GatewaySmokeEndpointTests`, `RoomSyncContractTests`, `ExecutionServiceTests`, `SignalRRoomHubTests`, `GatewayExecutionAndReplayTests`
  - `tests/SyncDev.IntegrationTests/` — `RedpandaMessagingIntegrationTests`, `RoomSyncPostgresIntegrationTests`, `PostgresInboxIntegrationTests`, `ExecutionPostgresIntegrationTests`

---

## 4. Architecture Decision Records (ADRs)

| ID | Decision | Alternatives Considered | Why Chosen | Files |
| :--- | :--- | :--- | :--- | :--- |
| **ADR-001..012** | *(See Phase 0/1 history: 5-service boundaries, Kafka+Outbox+Inbox, gRPC sync, schema-per-service Postgres, Piston isolation, server-verified SHA-256 evals, snippet-anchored AI edits, BYO Model Hub, fixed 768-d embeddings, Agent Framework, MCP PATs, `Aspire.Hosting.Dotnet`)* | — | — | `plan.md` |
| **ADR-013** | Fresh `core` schema instead of Supabase `public` tables; dev-only startup migrations | Sharing `public` tables with Node; startup migrations in prod | 7-day room expiry enables clean cutover without dual-stack table sharing; avoids multi-instance startup migration races | `CoreDbContext.cs`, `Program.cs` |
| **ADR-014** | Fix inherited Node flaws in .NET: active `clientId` takeover rejection, `host-only` `run` code check, non-snapshot `restore` guard, per-room `eventId`, `hints-only` interview default | Preserving legacy `api/room-sync.js` flaws | Closes session impersonation, read-only bypass, accidental code wipes, and cross-room `eventId` collisions | `RoomSyncService.cs`, `CoreDbContext.cs` |
| **ADR-015** | Trusted-proxy `ForwardedHeaders` + `AddRateLimiter` + Development-gated smoke endpoints | Raw `X-Forwarded-For` parsing; open smoke routes | Prevents rate-limit bypass/memory exhaustion and blocks unauthenticated Kafka publishing outside Development | `Program.cs`, `RoomSyncController.cs`, `PlatformController.cs` |
| **ADR-016** | `Gateway` passes full room test cases over authenticated gRPC `Evaluate`; `Execution` computes `code_sha256` & `tests_sha256` and returns redacted results | Cross-schema DB queries from `Execution` to `core` | Preserves schema isolation while running visible + hidden tests (including `csharp` and server-side `javascript`) in Piston | `ReplayController.cs`, `ExecutionGrpcService.cs` |
| **ADR-017** | `RoomHub` broadcasts `session-state` per connected member rather than once to a shared SignalR group | Single shared `Clients.Group(...).SendAsync("session-state", ...)` | Prevents hidden test cases from leaking to `participant` / `observer` clients over WebSockets | `RoomHub.cs` |

---

## 5. Active Contracts & Limits

- **Gateway REST:**
  - `GET/POST/OPTIONS /api/room-sync` (all 13 actions + `?health=1`; `12/min` create, `180/min` actions)
  - `POST /api/execute` (`12/min`; proxies to `ExecutionGrpc.Run`)
  - `POST /api/rooms/{roomId}/evaluate` (`12/min`; gRPC `ExecutionGrpc.Evaluate`, records verified `test-run` + broadcasts SignalR state, redacts hidden results for non-hosts)
  - `GET /api/rooms/{roomId}/replay` (authenticated chronological timeline)
- **Gateway SignalR (`/hubs/room`):** `JoinRoom`, `SendCodeChange`, `SendSessionCommand`, `Heartbeat`; server events: `joined`, `disconnected`, `code-change`, `session-state`, `room-error`, `execution-completed`.
- **Execution gRPC (`ExecutionGrpc`):** `Run`, `Evaluate` (12 languages via Piston including `csharp` and `javascript`, 50 KB output cap, `code_sha256`/`tests_sha256`).
- **Database Schemas:** `core`, `execution`, `integrations` (each with isolated EF migrations + outbox/inbox tables).

---

## 6. Security & Mode Invariants

1. **Hidden tests (`is_hidden = true`)** never reach non-hosts via REST, SignalR, evaluation responses, LLM prompts, RAG chunks, MCP tools, Kafka payloads, or logs.
2. **Active session & policy enforcement:** `join` rejects mismatched tokens on active `clientId` (`409`); `run`/`test-run`/`evaluate` cannot mutate room code in `host-only` rooms for non-hosts (`403`); `restore` rejects metadata-only events (`400`).
3. **AI never writes directly:** proposals require `canEdit(role, editPolicy)` + human acceptance; `baseRevision` + snippet anchoring prevent stale overwrites.
4. **No service mounts `docker.sock`:** untrusted code executes inside isolated Piston containers.
5. **Preserve legacy baseline until Phase 3 cutover.**

---

## 7. Verification & Caveats

- **`dotnet build SyncDev.slnx --no-restore -c Release --disable-build-servers`:** **PASS** (12 projects, 0 Warnings, 0 Errors).
- **`dotnet test tests/SyncDev.UnitTests/SyncDev.UnitTests.csproj --no-build -c Release`:** **PASS** (`35 passed, 0 failed, 0 skipped`).
- **`dotnet test tests/SyncDev.IntegrationTests/SyncDev.IntegrationTests.csproj --no-build -c Release`:** **PASS** (`4 passed, 0 failed` — Redpanda Kafka, PostgreSQL RoomSync, PostgreSQL Transactional Inbox, and PostgreSQL Execution persistence).
- **Environment Caveats:** `docker.exe` lives at `C:\Program Files\Docker\Docker\resources\bin\docker.exe`; `node_modules/` not yet installed (`npm ci` runs in Phase 3 Vite migration).

---

## 8. Next Step

Begin **Phase 3 — Cutover**:
- Add single-VM deployment config (`deploy/compose.yaml` with Caddy TLS, `pgvector/pgvector:pg17`, Redpanda, Piston, all 5 services) and Azure Bicep starter (`deploy/azure/`).
- Migrate frontend build from CRA (`react-scripts`) to **Vite** outputting directly to `services/SyncDev.Gateway/wwwroot` (`UseStaticFiles` + `MapFallbackToFile("index.html")`), install `@microsoft/signalr` + `vitest`, default `src/socket.js` to SignalR, and verify all frontend tests + Vite build.
- Remove legacy Node.js backend (`server.js`, `api/`, `server/`, `vercel.json`, `supabase/`, Node backend smoke/API tests and server deps in `package.json`), update `AGENTS.md` and `.github/workflows/ci.yml`.
