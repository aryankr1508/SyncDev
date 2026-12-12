# SyncDev Project State (LLM-Readable Context Ledger)

> **Purpose:** Compact, factual source of truth for any AI agent or engineer resuming work on SyncDev. Record only verified files, symbols, contracts, decisions, and test results. Never store secrets or credentials here.

---

## 1. Status

- **Current Phase:** Phase 1 — Gateway Parity (**COMPLETE**, security & reliability review fixes applied)
- **Active Branch:** `Aryan/dotnet10-platform`
- **Production Today:** Legacy Node.js / Vercel / Supabase stack (`master`: [api/room-sync.js](api/room-sync.js), [api/execute.js](api/execute.js), [api/keepalive.js](api/keepalive.js), [server.js](server.js)) still serves production until Phase 3 cutover.
- **Canonical Plan:** [plan.md](plan.md) (SyncDev v3 — .NET 10 Microservices + Kafka/Redpanda + gRPC + SignalR + AI/RAG/MCP; §11 SaaS/Embedded/Self-Hosted architecture)

---

## 2. Architecture Snapshot

- **Runtime & Build:** `.NET SDK 10.0.405` (`global.json` pins `10.0.100`, `latestMinor`), `SyncDev.slnx`, Central Package Management (`Directory.Packages.props`), lockfiles (`RestorePackagesWithLockFile=true`), strict analyzers (`TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`), `.editorconfig`, local tool manifest (`dotnet-tools.json` with `dotnet-ef 10.0.16`).
- **5 .NET 10 Services orchestrated by Aspire (`SyncDev.AppHost`, `Aspire.Hosting.Dotnet 17.0.1`):**
  1. `SyncDev.Gateway` — ASP.NET Core 10 MVC + EF Core 10 (`core` schema on PostgreSQL via `Npgsql` + `EFCore.NamingConventions`) + `RoomSyncController` (`/api/room-sync` full 13-action parity, trusted `ForwardedHeaders`, built-in `AddRateLimiter` 180/min + bounded `IMemoryCache` 12/min create limiter) + `OutboxRelayHostedService` + `RoomRetentionHostedService` + SignalR + OpenAPI + YARP + Development-only `/api/platform/smoke-event`
  2. `SyncDev.Execution` — gRPC (`ExecutionGrpc`) skeleton
  3. `SyncDev.Intelligence` — gRPC (`IntelligenceGrpc`) + `/mcp` skeleton
  4. `SyncDev.Knowledge` — gRPC (`KnowledgeGrpc`) skeleton
  5. `SyncDev.Integrations` — Worker + EF Core 10 (`integrations` schema) + `PostgresInboxStore` (transactional inbox) + `RoomEventSmokeConsumer` + Development-only `/api/integrations/smoke-events`
- **Transport Split:**
  - `Messaging:Transport=Kafka` (`Confluent.Kafka 2.16.0`, keyed by `roomId`, `traceparent` header + `EventEnvelopeV1.TraceParent`, `IInboxStore.ExecuteInTransactionAsync`, exponential backoff retry `MaxConsumerRetries=3` before `.dlq` routing)
  - `Messaging:Transport=InMemory` (`InMemoryMessageBus`, `InMemoryInboxStore`, `InMemoryDeadLetterStore`) for unit tests and `AppHost:Profile=lite`
- **Aspire Containers (`full` profile):** `pgvector/pgvector:pg17`, `redpandadata/redpanda:v24.3.1`, `ollama/ollama:0.6.8`, `ghcr.io/engineer-man/piston@sha256:2f66b7...` (`--privileged`).

---

## 3. File Map

- **Build, Tooling & CI:**
  - `global.json`, `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`, `dotnet-tools.json`, `SyncDev.slnx`
  - `.github/workflows/ci.yml` — Node `verify` job + `dotnet-verify` (`dotnet restore --locked-mode`, `dotnet build`, `dotnet test --filter "Category!=Integration"`)
  - `.gitignore` — Ignores `bin/`, `obj/`, `.vs/`, `.aspire/`, `TestResults/` while keeping `packages.lock.json` tracked
- **Shared Libraries (`shared/`):**
  - `shared/SyncDev.Domain.Primitives/` — `SessionLimits`, `RoomEnums`, `RoomPolicies` (includes `DefaultAiPolicyForMode`), `SecretHasher`
  - `shared/SyncDev.Contracts/` — Protobuf contracts (`events.proto`, `execution.proto`, `intelligence.proto`, `knowledge.proto`)
  - `shared/SyncDev.Messaging/` — `TopicNames`, `IMessageBus`, `IIntegrationEventConsumer`, `IInboxStore` (`ExecuteInTransactionAsync`), `InMemoryMessageBus`, `KafkaMessageBus`, `KafkaConsumerHostedService`, `MessagingLog`, `MessagingOptions`, `MessagingServiceCollectionExtensions`
  - `shared/SyncDev.ServiceDefaults/` — `ServiceDefaultsExtensions`, `CorrelationIdMiddleware`
- **Services & Orchestration:**
  - `services/SyncDev.Gateway/Data/` — `CoreDbContext` (`core` schema, composite PK `(room_id, event_id)`), `CoreDbContextFactory`, Entities, `Migrations/20261212101541_InitialCoreSchema.cs` (includes `core.prune_syncdev_room_events()` trigger)
  - `services/SyncDev.Gateway/Services/` — `RoomSyncContracts`, `RoomSyncException`, `RoomSyncService` (active session takeover guard, `host-only` `run`/`test-run` edit check, non-snapshot restore guard, per-room `eventId`, mode-based `aiPolicy`, outbox persistence), `OutboxRelayHostedService`, `RoomRetentionHostedService`
  - `services/SyncDev.Gateway/Controllers/` — `PlatformController`, `RoomSyncController`
  - `services/SyncDev.Integrations/Data/` — `IntegrationsDbContext` (`integrations` schema), `IntegrationsDbContextFactory`, `PostgresInboxStore`, `Migrations/20261212101613_InitialIntegrationsSchema.cs`
  - `services/SyncDev.Execution/`, `services/SyncDev.Intelligence/`, `services/SyncDev.Knowledge/`, `SyncDev.AppHost/`
- **Tests (`tests/`):**
  - `tests/SyncDev.UnitTests/` — `DomainPrimitivesTests`, `InMemoryMessagingTests`, `GatewaySmokeEndpointTests`, `RoomSyncContractTests`
  - `tests/SyncDev.IntegrationTests/` — `RedpandaMessagingIntegrationTests` (`Testcontainers.Redpanda`), `RoomSyncPostgresIntegrationTests`, `PostgresInboxIntegrationTests` (`Testcontainers.PostgreSql`)

---

## 4. Architecture Decision Records (ADRs)

| ID | Decision | Alternatives Considered | Why Chosen | Files |
| :--- | :--- | :--- | :--- | :--- |
| **ADR-001** | Split into 5 .NET 10 services along isolation/scaling boundaries | Single monolith; per-entity microservices | Separates untrusted execution, long LLM/agent runs, CPU-heavy RAG indexing, and external webhooks without distributed transactions across rooms/users | `plan.md`, `services/*` |
| **ADR-002** | Kafka (Redpanda) + Transactional Outbox + DB-Transactional Inbox + retry/backoff + `.dlq` | In-memory pre-mark inbox; immediate DLQ | Guarantees crash-safe atomic inbox+effect commits and survives transient downstream outages | `shared/SyncDev.Messaging/*`, `PostgresInboxStore.cs` |
| **ADR-003** | gRPC for sync wait paths; Kafka for async domain events | REST everywhere; Kafka for chat streaming | Low-latency streaming for AI tokens & sandbox runs; decoupled durability for events | `shared/SyncDev.Contracts/Protos/*` |
| **ADR-004** | Single PostgreSQL 17 + `pgvector` instance with schema-per-service | Separate DB servers per service | Zero cross-schema joins + clean bounded contexts without multi-DB operational overhead | `CoreDbContext.cs`, `IntegrationsDbContext.cs` |
| **ADR-005** | Piston isolated runner (pinned digest, `--privileged` on dedicated container, no `docker.sock` in app services) | `Process.Start`; mounting `docker.sock` in API | Contains untrusted code blast radius and enables C# + JS server-verified evaluation | `SyncDev.AppHost/Program.cs` |
| **ADR-006** | Server-authoritative evaluation (`code_sha256` + `tests_sha256`) | Client-side JS test scoring | Prevents candidate tampering and keeps hidden tests off client devices | `execution.proto` |
| **ADR-007** | Snippet-anchored AI diff hunks (`originalSnippet` + `baseRevision`) | Line-number-only patches; full-file overwrite | Survives small concurrent human edits and rejects stale overwrites safely | `plan.md` |
| **ADR-008** | Model Hub BYO keys with envelope encryption + write-only UI + SSRF guard | Plaintext DB keys; env-only global model | Protects user API keys and blocks internal network probing from custom base URLs | `plan.md` |
| **ADR-009** | Fixed platform embedding model (`nomic-embed-text`, 768-d) | Per-workspace variable embedding models | Keeps vector dimensions and HNSW index consistent across the knowledge base | `plan.md` |
| **ADR-010** | Microsoft Agent Framework + `Microsoft.Extensions.AI` | Custom provider SDK wrappers | Provider-agnostic `IChatClient` (Ollama locally, BYO/cloud APIs in prod) + durable workflows | `plan.md` |
| **ADR-011** | MCP Server (`/mcp` via YARP) secured by hashed, scoped, expiring PATs | Unauthenticated MCP; sharing hostKey | Least-privilege tool registration from caller role with hidden-test redaction | `plan.md` |
| **ADR-012** | Use `Microsoft.NET.Sdk` + `Aspire.Hosting.Dotnet` (`AddDotnetProject`) & lazy `IMessageBus` resolution | Obsolete `Aspire.AppHost.Sdk` (`ASPIRE012`); eager DI transport selection | Avoids obsolete SDK warning and ensures `WebApplicationFactory` `UseSetting` overrides resolve cleanly | `SyncDev.AppHost/*`, `MessagingServiceCollectionExtensions.cs` |
| **ADR-013** | Fresh `core` schema instead of mapping onto Supabase `public` tables; startup migrations dev-only | Sharing `public` tables with Node during transition; startup `MigrateAsync` in prod | Rooms expire in 7 days so cutover can start empty without live dual-stack table sharing; avoids multi-instance migration races in prod | `CoreDbContext.cs`, `Program.cs`, `plan.md` |
| **ADR-014** | Harden inherited Node flaws in .NET: active `clientId` takeover rejection, `host-only` `run` code-write check, non-snapshot `restore` guard, per-room `eventId`, `hints-only` interview default | Preserving legacy `api/room-sync.js` flaws | Closes session impersonation, read-only bypass, accidental code wipes, and cross-room `eventId` collisions | `RoomSyncService.cs`, `CoreDbContext.cs` |
| **ADR-015** | Trusted-proxy `ForwardedHeaders` + `AddRateLimiter` + Development-gated smoke endpoints | Raw `X-Forwarded-For` header parsing; open smoke routes | Prevents rate-limit bypass/memory exhaustion and blocks unauthenticated Kafka publishing outside Development | `Program.cs`, `RoomSyncController.cs`, `PlatformController.cs` |

---

## 5. Active Contracts & Limits

- **Gateway Room Sync (`RoomSyncController`, `/api/room-sync`):**
  - `GET ?health=1` -> `200 { status: "ok", transport: "dotnet-efcore", sessionProtocol: 3 }` (or `503` if DB unreachable)
  - `GET ?roomId&clientId&clientToken` -> role-filtered `RoomStateDto` (`Cache-Control: no-store`, `tests` excludes `isHidden` for non-hosts, `events` <= 80, `stateVersion` string)
  - `POST` actions: `create`, `join`, `heartbeat`, `code`, `checkpoint`, `restore`, `settings`, `role`, `test-upsert`, `test-delete`, `run`, `test-run`, `leave` (`12/min` create, `180/min` actions via `RemoteIpAddress` + trusted `ReverseProxy:KnownProxies`)
- **Database Schemas:**
  - `core`: `syncdev_rooms`, `syncdev_room_clients`, `syncdev_room_events` (PK `(room_id, event_id)`, trigger prunes >120/room), `syncdev_room_tests`, `outbox_messages`, `__EFMigrationsHistory`.
  - `integrations`: `inbox_messages` (PK `(message_id, consumer_group)`), `integration_audit_entries`, `__EFMigrationsHistory`.
- **Topics (`TopicNames.cs`):** `syncdev.room.events.v1`, `syncdev.execution.requests.v1`, `syncdev.execution.results.v1`, `syncdev.ai.run-events.v1`, `syncdev.knowledge.ingest.v1`, `syncdev.knowledge.indexed.v1` (+ `.dlq`).

---

## 6. Security & Mode Invariants

1. **Hidden tests (`is_hidden = true`)** never reach non-hosts via REST, SignalR, LLM prompts, RAG chunks, MCP tools, Kafka payloads, or logs.
2. **Active session & policy enforcement:** `join` rejects mismatched tokens on active `clientId` (`409`); `run`/`test-run` cannot mutate room code in `host-only` rooms for non-hosts (`403`); `restore` rejects metadata-only events (`400`); `interview` defaults `aiPolicy` to `hints-only`.
3. **AI never writes directly:** proposals require `canEdit(role, editPolicy)` + human acceptance; `baseRevision` + snippet anchoring prevent stale overwrites.
4. **Secrets stay server-side:** only `REACT_APP_*` (later Vite-prefixed) reach the browser.
5. **No service mounts `docker.sock`:** untrusted code executes inside isolated sandbox runners with egress disabled.
6. **Preserve legacy baseline:** do not delete Node backend or break `npm run verify` until Phase 3 cutover.

---

## 7. Verification & Caveats

- **`dotnet build SyncDev.slnx --no-restore -c Release --disable-build-servers`:** **PASS** (12 projects, 0 Warnings, 0 Errors).
- **`dotnet test tests/SyncDev.UnitTests/SyncDev.UnitTests.csproj --no-build -c Release`:** **PASS** (`30 passed, 0 failed, 0 skipped`).
- **`dotnet test tests/SyncDev.IntegrationTests/SyncDev.IntegrationTests.csproj --no-build -c Release`:** **PASS** (`3 passed, 0 failed` — Redpanda Kafka trace, PostgreSQL RoomSync migration/trigger/redaction, and PostgreSQL Transactional Inbox rollback/commit/dedup).
- **Environment Caveats:**
  - `docker.exe` lives at `C:\Program Files\Docker\Docker\resources\bin\docker.exe` (prepend to `PATH` when running Testcontainers/Aspire from this shell).
  - `node_modules/` is not installed in this fresh clone (`npm ci` needed before running `npm run verify` locally).

---

## 8. Next Step

Begin **Phase 2 — Real-Time + Execution Service**:
- Add SignalR `RoomHub` (`/hubs/room`) in `SyncDev.Gateway` + client `SignalRRoomTransport` behind `src/socket.js`.
- Implement `SyncDev.Execution` (`ExecutionGrpc.Run` and `ExecutionGrpc.Evaluate` backed by Piston isolated runner with installed language packages, `execution` Postgres schema + `executions`/`run_logs`/`inbox_messages`/`outbox_messages`, adding C# and server-verified JS alongside Java, Python, C, C++, SQL).
- Wire `Gateway -> ExecutionGrpc` + Kafka `execution.requests`/`execution.results` + server-verified (`code_sha256`, `tests_sha256`) evaluation & replay endpoints.
