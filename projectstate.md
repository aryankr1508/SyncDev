# SyncDev Project State (LLM-Readable Context Ledger)

> **Purpose:** Compact, factual source of truth for any AI agent or engineer resuming work on SyncDev. Record only verified files, symbols, contracts, decisions, and test results. Never store secrets or credentials here.

---

## 1. Status

- **Current Phase:** Phases 0–9 + SaaS Core & Phase 10 (React 19 + Vite + Radix + `i18next` + Razor public status) — **COMPLETE**
- **Active Branch:** `Aryan/dotnet10-platform`
- **Production Stack:** Unified .NET 10 platform (`SyncDev.Gateway` serving Vite React SPA, OIDC/Cookie accounts, Multi-tenant Workspaces + Problem Library, SignalR `/hubs/room`, REST + Razor Shareable Reports, Copilot & Model Hub APIs; `SyncDev.Intelligence` gRPC + Model Hub + `Microsoft.Extensions.AI` router; `SyncDev.Execution` gRPC + Piston; `SyncDev.Integrations` / `Knowledge`).
- **Canonical Plan:** [plan.md](plan.md) (SyncDev v3 — .NET 10 Microservices + Kafka/Redpanda + gRPC + SignalR + AI/RAG/MCP; §11 SaaS/Embedded/Self-Hosted architecture)

---

## 2. Architecture Snapshot

- **Runtime & Build:** `.NET SDK 10.0.405` (VS 18 / 2026 MSBuild + CLI), `SyncDev.slnx`, CPM (`Directory.Packages.props`), lockfiles (`--locked-mode`), strict analyzers (`TreatWarningsAsErrors=true`), Node.js 20+ + Vite `6.4.6` + Vitest `3.2.7`.
- **Aspire Local Stack (`SyncDev.AppHost` `full` profile):** Orchestrates `pgvector/pgvector:pg17` (persistent `syncdev-pgdata` + `UserSecretsId`), `redpandadata/redpanda:v24.3.1`, `ollama/ollama:0.6.8` (`syncdev-ollama`), pinned Piston (`syncdev-piston` mounted at `/piston/packages`, WSL2 cgroup v2), and all 5 .NET services (`syncdev-gateway`, `syncdev-execution`, `syncdev-intelligence`, `syncdev-knowledge`, `syncdev-integrations`). Supports `AppHost:Profile=lite` (`InMemory` messaging, no Redpanda/Ollama/Piston) and VS MSBuild bundle path fallback (`$(UserProfile)\.aspire\bundle`).
- **Knowledge & RAG Stack (Phase 6):**
  - **`SyncDev.Knowledge` (`knowledge` schema):** `KnowledgeDbContext` (`documents`, `chunks` with `vector(768)` + `HNSW` cosine index & `tsvector` GIN full-text index, `inbox_messages`) via `InitialKnowledgeSchema` migration, `KnowledgePostgresInboxStore`, and `RoomEventIngestionConsumer` (indexing `checkpoint`/`ai-patch` notes in `debugging` mode only). Protected by `UseServiceJwtProtection("syncdev-knowledge")`.
  - **Chunking, Embeddings & Hybrid RRF:** `DocumentChunker` (heading-aware markdown + symbol-aware code + binary/extension/512KB checks), `OllamaKnowledgeEmbeddingService` (`nomic-embed-text` 768-d with deterministic trigram fallback), and `HybridSearchService` enforcing SQL-level `workspace_id`/`scope`/`visibility`/`room_id` filtering **before** pgvector + FTS Reciprocal Rank Fusion (`MinCosineSimilarity >= 0.25` cutoff).
  - **Gateway & Copilot `@docs` Grounding:** `KnowledgeController` (`/api/workspaces/{workspaceId}/knowledge`, multipart `.md`/code upload in-memory never touching disk/wwwroot, `index-problems` explicitly excluding `ProblemTests`/hidden tests, delete), `CopilotController` `@docs` search + citation forwarding, and `IntelligenceGrpcService` returning explicit `"Not found in knowledge base"` when `@docs` yields zero matching hits.
  - **Frontend UI (`src/`):** `WorkspaceHubBar.js` Knowledge Base tab (upload/add docs, index workspace problems, live hybrid search preview, delete) and `CopilotDrawer.js` `@docs` chip/toggle + grounded `Knowledge citations` badges.
- **Agent Orchestration & Workflows (Phase 7):**
  - **Durable Run Engine (`ai.ai_runs` / `ai.ai_run_steps` / `ai.ai_proposals`):** `AddProposalVerificationFields`, `AddAiRunIdempotencyAndProps`, and `AddAiRunLeaseAndRecovery` migrations; `AiRunWorker` (`FOR UPDATE SKIP LOCKED` atomic claim inside EF execution strategy, 30s leases with 10s scoped renewal, cancellation polling, bounded `MaxResumeAttempts = 2` lease recovery).
  - **Workflows (`IAiRunWorkflow` in `AgentWorkflows.cs`):** `CopilotAgentWorkflow` (`copilot-agent`), `FixVerifyWorkflow` (`fix-verify`), `EvidencePanelWorkflow` (`evidence-panel`, 3-analyst concurrent fan-out across isolated scopes + scorecard draft requiring human sign-off), `InterviewerCopilotWorkflow` (`interviewer-copilot`, host-only), `ReplayChaptersWorkflow` (`replay-chapters`), `TutorWorkflow` (`tutor`), and `IncidentWriterWorkflow` (`incident-writer`).
  - **Server-Verified Proposal Gate:** `CopilotController.VerifyProposal` anchors hunks against `BaseRevision` (falling back to `room.Code` for un-edited rooms), hashes patched code (`SHA-256`), executes all room tests via `ExecutionGrpc`, and records `CompleteVerification` (`code_sha256` + `evaluation_id`). `CopilotController.Apply` + `RoomSyncService.ApplyAiPatchAsync` enforce `code_sha256` match before persisting.
  - **Frontend Agent UX:** `CopilotDrawer.js` (`Ask | Edit | Agent` tabs, live run status/cancel, automatic `verifyAiProposal` + `[Accept]`), `SessionLabPanel.js` (`AI Chapters` jump chips in Timeline + `AI Evidence Panel` scorecard drafter in Report).

---

## 3. File Map

- **Shared Primitives & Contracts:** `shared/SyncDev.Domain.Primitives/` (`SessionLimits`, `RoomEnums`, `RoomPolicies`, `SecretHasher`, `WorkspacePlans`, `SnippetAnchor`), `shared/SyncDev.Contracts/Protos/` (`execution.proto`, `intelligence.proto`, `knowledge.proto`)
- **Intelligence Service (`services/SyncDev.Intelligence/`):** `Program.cs`, `Data/IntelligenceDbContext.cs` (`InitialIntelligenceSchema`, `AddIntelligenceDataProtectionKeys`, `AddProposalVerificationFields`, `AddAiRunIdempotencyAndProps`, `AddAiRunLeaseAndRecovery`, `IntelligencePostgresInboxStore`, `Data/Entities/*`), `Security/` (`ApiKeyProtector`, `SsrfUrlGuard`), `Services/` (`PromptCatalog`, `ModelProviderAdapter`, `ModelRouterService`, `IntelligenceGrpcService`, `AiRunWorker`, `IAiRunWorkflow`, `AgentWorkflows`), `Prompts/*.md`
- **Knowledge Service (`services/SyncDev.Knowledge/`):** `Program.cs`, `Data/` (`KnowledgeDbContext`, `InitialKnowledgeSchema` + HNSW/GIN indexes, `KnowledgeDbContextFactory`, `KnowledgePostgresInboxStore`, `Entities/KnowledgeEntities.cs`), `Consumers/RoomEventIngestionConsumer.cs`, `Services/` (`DocumentChunker`, `EmbeddingService`, `HybridSearchService`, `KnowledgeGrpcService`)
- **Gateway (`services/SyncDev.Gateway/`):** `Program.cs`, `appsettings.json`, `Services/RoomSyncService.cs`, `Controllers/` (`CopilotController`, `ModelHubController`, `KnowledgeController` + Phase 1–4 controllers)
- **Frontend UI (`src/`):** `src/components/CopilotDrawer.js` (+ `.test.js`), `src/components/WorkspaceHubBar.js`, `src/components/WorkspaceHeader.js`, `src/components/OutputPanel.js`, `src/Pages/EditorPage.js`, `src/utils/productApi.js`, `src/utils/signalrRoomTransport.js`
- **AppHost & Tooling (`SyncDev.AppHost/`, root):** `SyncDev.AppHost.csproj` (`UserSecretsId`, VS MSBuild `DcpDir`/`AspireDashboardDir` fallback), `Program.cs` (`syncdev-piston:/piston/packages`, `full`/`lite` profiles), `appsettings.json`, `vite.config.js` (Chokidar v4 RegExp `watch.ignored` for `.vs`/`bin`/`obj`)
- **Tests:** `src/**/*.test.js` (23 Vitest files, 87 tests); `tests/SyncDev.UnitTests/` (134 tests incl. `Phase8McpAndIntegrationsTests`, `Phase9GrowthAndSaaSTests`, `AgentWorkflowsTests`, `KnowledgeRagTests`, `SecurityHardeningRegressionTests`, `PistonBootstrapHostedServiceTests`); `tests/SyncDev.Evals/` (4 eval tests); `tests/SyncDev.IntegrationTests/` (10 Testcontainers Postgres + Redpanda tests).

---

## 4. Architecture Decision Records (ADRs)

| ID | Decision | Alternatives Considered | Why Chosen | Files |
| :--- | :--- | :--- | :--- | :--- |
| **ADR-001..022** | *(Phases 0–4: 5-service boundaries, Kafka+Outbox+Inbox, gRPC, schema isolation, Piston, SHA-256 evals, Vite SPA into `Gateway/wwwroot`, `$0/month` Compose `--migrate-only`, Cookie/OIDC auth, tenant `ITenantAccessor`, Razor reports)* | — | — | `plan.md`, `Gateway/` |
| **ADR-023** | Gateway remains public entry point enforcing role/`ai_policy` & `SnippetAnchor` patch commits (`ai-patch` + pre-patch snapshot), calling `SyncDev.Intelligence` over gRPC (`http://syncdev-intelligence`) | Direct browser calls to `Intelligence` or letting LLM responses write room state directly | Keeps auth, rate limits, room locking, SignalR broadcasts, and untrusted code boundaries enforced in one place with atomic undo history | `CopilotController.cs`, `RoomSyncService.cs`, `Program.cs` |
| **ADR-024** | Envelope-encrypt BYO API keys with ASP.NET Data Protection (`ApiKeyProtector`) and validate URLs with DNS-resolving `SsrfUrlGuard` before outbound calls | Storing keys in plaintext/env vars or trusting unvalidated custom URLs | Supports multi-tenant SaaS & self-hosted Ollama securely while blocking SSRF to cloud metadata / private RFC1918 networks | `ApiKeyProtector.cs`, `SsrfUrlGuard.cs` |
| **ADR-025** | Versioned `.md` prompts (`PromptCatalog`) + explicit `<syncdev_untrusted_*>` delimiters + `ModelRouterService` fallback chain with hard `LocalModelsOnly` & token budget enforcement | Hardcoded string prompts or direct provider SDK calls per feature | Centralizes prompt injection boundaries, GenAI OTel tracing, token cost governance, and seamless cloud-to-Ollama failover | `PromptCatalog.cs`, `ModelRouterService.cs` |
| **ADR-026** | Internal service-to-service HS256 JWTs (`ServiceJwtAuth` + `UseServiceJwtProtection`) with isolated `piston_sandbox` Docker network | Unauthenticated internal HTTP/gRPC endpoints on shared Docker bridge | Prevents container/lateral callers (including Piston) from calling Execution/Intelligence RPCs directly | `ServiceJwtAuth.cs`, `Execution/Program.cs`, `Intelligence/Program.cs`, `deploy/compose.yaml` |
| **ADR-026a** | Service JWT uses shared symmetric key with `sub=gateway` claim as a convention; `CompleteVerification` requires `sub=gateway`. This is **not proof of caller identity** — a real fix is per-service keys or mTLS (future). | Relying on shared secret alone; caller could forge token if key is compromised | Convention works for local dev; migration to per-service keys/mTLS planned for production hardening | `ServiceJwtAuth.cs`, `IntelligenceGrpcService.cs` |
| **ADR-027** | DB-backed ASP.NET Data Protection keys (`core.data_protection_keys`, `ai.data_protection_keys`), `AuditLogEntity`, fail-closed EF tenant query filters, and `FOR UPDATE SKIP LOCKED` outbox batching inside EF execution strategy | Ephemeral in-memory key rings, fail-open `WorkspaceId == null` filters, unlocked outbox scans | Survives redeploys without invalidating encrypted cookies/BYO keys, guarantees tenant isolation, and allows multi-replica outbox safety | `CoreDbContext.cs`, `IntelligenceDbContext.cs`, `OutboxRelayHostedService.cs` |
| **ADR-028** | Server-verified-only evaluations (public `"test-run"` rejected `403`, 30s evaluation deadline, hidden rows redacted), server-stored `GetProposal` hunks, OIDC `(provider, subject)` + `email_verified` linking, config-only `AllowlistedLocalHosts`, and SSRF `ConnectCallback` | Client-supplied `test-run` counts, client-supplied apply hunks, email-only OIDC matching, auto-redirect DNS-rebindable `HttpClient` | Preserves tamper-evident report integrity, prevents account/proposal spoofing, and blocks DNS-rebinding & 302 metadata SSRF | `RoomSyncService.cs`, `ReplayController.cs`, `CopilotController.cs`, `WorkspaceContextService.cs`, `SsrfUrlGuard.cs` |
| **ADR-029** | `SyncDev.Knowledge` stores chunked docs + `vector(768)` HNSW cosine & `tsvector` GIN indexes in isolated `knowledge` schema, enforcing SQL-level `workspace_id`/`scope`/`visibility`/`room_id` filtering + cosine `>= 0.25` cutoff before RRF ranking | Client-filtered vector results, on-disk `wwwroot` file uploads, or ungrounded Copilot `@docs` guesses | Guarantees zero cross-tenant or host-only leaks during search ranking, keeps uploaded text in DB only, and prevents fabricated `@docs` answers | `HybridSearchService.cs`, `KnowledgeController.cs`, `InitialKnowledgeSchema.cs` |
| **ADR-030** | Pin AppHost `<UserSecretsId>`, mount `syncdev-piston` at `/piston/packages`, add conditional `DcpDir`/`AspireDashboardDir` bundle fallback for VS MSBuild (`net472`), and use RegExp `watch.ignored` in Vite 6 | Ephemeral random Postgres passwords per run, unmounted `/piston`, glob ignore strings in Chokidar v4 | Prevents `28P01` Postgres volume password mismatch across runs, fixes Piston `/piston` startup, enables VS `F5` alongside `dotnet build`, and avoids `.vs` `EBUSY` watch crashes | `SyncDev.AppHost.csproj`, `SyncDev.AppHost/Program.cs`, `vite.config.js` |
| **ADR-031** | Durable `ai_runs` queue (`AiRunWorker`) with `FOR UPDATE SKIP LOCKED` + lease renewal/recovery in separate DI scopes + Gateway `VerifyProposal` (`code_sha256` + `evaluation_id`) | In-process `Task.Run` background tasks or letting Intelligence read hidden tests directly | Survives worker crashes cleanly without duplicate claims/EF concurrency bugs and keeps hidden tests & verification authoritative inside Gateway → Execution | `AiRunWorker.cs`, `AgentWorkflows.cs`, `CopilotController.cs`, `RoomSyncService.cs` |
| **ADR-032** | Shared outbound resilience policy is tuned for long POSTs (`ServiceDefaultsExtensions.ConfigureLongRunningCalls`: 120 s attempt / 180 s total, **no retry of unsafe methods**); LLM calls get explicit gRPC deadlines (`AI:ChatDeadlineSeconds`, default 120) and a per-provider budget (`AI:ProviderTimeoutSeconds`, default 60) after which `ModelRouterService` falls back to the next route; failures return secret-free reasons (`rate limited`, `model not found`, `timed out`, …); `OllamaBootstrapHostedService` pulls `AI:OllamaAutoPullModels` in the background | Stock Aspire standard handler (10 s / 30 s, retries POST) on every HttpClient incl. gRPC; treating provider timeouts as caller cancellation; empty Ollama with no models | The stock policy cancelled Copilot calls that took >10 s ("worked once, then failed") and could have re-run user code / re-billed an LLM generation on retry; fallback must engage on provider timeouts, and the local fallback needs a model to exist | `ServiceDefaultsExtensions.cs`, `ModelRouterService.cs`, `ModelProviderAdapter.cs`, `OllamaBootstrapHostedService.cs`, `CopilotController.cs`, `SyncDev.AppHost/Program.cs`, `deploy/compose.yaml` |

---

## 5. Active Contracts & Limits

- **Gateway AI, Knowledge & Model Hub REST:**
  - `GET /api/rooms/{roomId}/copilot/messages`, `POST /api/rooms/{roomId}/copilot/chat` (supports `useDocs` / `@docs`), `POST /api/rooms/{roomId}/copilot/assist`, `POST /api/rooms/{roomId}/copilot/verify`, `POST /api/rooms/{roomId}/copilot/apply`
  - `POST /api/rooms/{roomId}/copilot/runs`, `GET /api/rooms/{roomId}/copilot/runs/{runId}`, `POST /api/rooms/{roomId}/copilot/runs/{runId}/cancel`
  - `GET /api/workspaces/{workspaceId}/ai`, `POST/DELETE /api/workspaces/{workspaceId}/ai/providers`, `POST /api/workspaces/{workspaceId}/ai/providers/test`, `PUT /api/workspaces/{workspaceId}/ai/routes`, `PUT /api/workspaces/{workspaceId}/ai/budget`
  - `GET /api/workspaces/{workspaceId}/knowledge`, `POST /api/workspaces/{workspaceId}/knowledge`, `POST /api/workspaces/{workspaceId}/knowledge/upload`, `POST /api/workspaces/{workspaceId}/knowledge/search`, `POST /api/workspaces/{workspaceId}/knowledge/index-problems`, `DELETE /api/workspaces/{workspaceId}/knowledge/{documentId}`
- **SignalR:** `copilot-update` (shared room thread events incl. citations), `code-change` (`origin: "+ai-apply"`), `session-state`
- **gRPC Contracts:** `IntelligenceGrpc`, `ExecutionGrpc`, `KnowledgeGrpc` (`Search`, `IngestDocument`, `ListDocuments`, `DeleteDocument`)
- **Database Schemas:** `core`, `execution`, `integrations`, `ai`, `knowledge`

---

## 6. Security & Mode Invariants

1. **Hidden tests (`is_hidden = true`)** never reach non-hosts (`ProblemsController` viewers redacted, `ReplayController` returns `hiddenPassed`/`hiddenTotal` aggregates only without per-test rows or `testsSha256`) or AI prompts/proposals/RAG chunks/logs; public `"test-run"` is rejected (`403`) so verified scores originate solely from server `ExecutionGrpc.Evaluate` (`30s` deadline).
2. **AI never writes code directly:** `CopilotController.Apply` loads server-persisted proposals via `GetProposal` (ignoring client-supplied hunks), requires `canEdit(role, editPolicy)` + explicit user acceptance + `SnippetAnchor` verification (`409 Conflict` if stale).
3. **BYO keys & auth state persist safely:** `ApiKeyProtector` encrypts with DB-backed Data Protection key rings (`core`/`ai.data_protection_keys`) and throws on corrupt keys; keys are masked (`sk-…xxxx`) on read, never logged or emitted to Kafka/OTel.
4. **SSRF, Auth & Tenant Policy:** `SsrfUrlGuard` disables redirects, validates resolved IPs in `SocketsHttpHandler.ConnectCallback`, and uses config-only `AI:AllowlistedLocalHosts`; `LocalModelsOnly` hard-refuses cloud routes; OIDC resolves `(provider, subject)` first and links email only when `email_verified=true`; EF tenant filters fail closed; `Origin` CSRF + `Services:InternalAuthKey` JWTs protect Gateway & gRPC services; Piston sits on an isolated `piston_sandbox` internal network.
5. **Interview `hints-only` policy & SignalR hardening:** blocks `Edit` / `Agent` / `inline-edit` / `fix-chip` for non-hosts, randomizes untrusted prompt fence nonces, removes disconnected SignalR connections from groups, rate-limits hub invocations (`240/min`), and broadcasts lightweight `code-change` deltas without storing plaintext client tokens in hub state.

---

## 7. Verification & Caveats

- **`npm run verify` (`eslint . && vitest run && vite build`):** **PASS** (`23 test files, 87 passed`; React `19.3.1` + `i18next` + `eslint-plugin-i18next` enforced across all `src/**/*.js` except tests, built into `services/SyncDev.Gateway/wwwroot`).
- **`dotnet build SyncDev.slnx --no-restore -c Release`:** **PASS** (16 projects, 0 Warnings, 0 Errors).
- **`dotnet test tests/SyncDev.UnitTests -c Release --no-build`:** **PASS** (`134 passed, 0 failed, 0 skipped`).
- **`dotnet test tests/SyncDev.Evals -c Release --no-build`:** **PASS** (`4 passed, 0 failed, 0 skipped`).
- **t01:** Fixed failing unit test `StartRunRejectsSecondActiveRunForSameRoom` - root cause: EF Core InMemory provider query tracking issue in `IntelligenceGrpcService.StartRun` active-run query; fix: added `.AsNoTracking()` to the query ensuring the InMemory provider correctly finds active runs per room.
- **t02:** Generated EF migration ai_runs_one_active_per_room_idx and mapped Postgres 23505 to ResourceExhausted; added integration test (note: Docker unavailable)
- **t03:** Committed remaining uncommitted Slice A files as ONE commit after running the full gate (git status, explicit path staging, dotnet build, dotnet test unit+Evals, commit "Phase 7 hardening slice A")
- **t04:** Core schema: added RoomFileEntity (core.room_files: room_id, path, content, language, updated_at, unique (room_id,path), content max 100000 chars, path validated as safe relative path, max 20 files per room) to CoreDbContext with an EF migration (20261213215408_AddRoomFileEntity)
- **`dotnet test tests/SyncDev.IntegrationTests -c Release --no-build`:** **PASS** (`10 passed, 0 failed, 0 skipped` incl. `KnowledgePostgresIntegrationTests`, `IntelligencePostgresIntegrationTests`, `ExecutionPostgresIntegrationTests`, `RoomSyncPostgresIntegrationTests`, `IntegrationsPostgresIntegrationTests`).
- **2026-12-14 Hardening & Verification Pass:** Committed Piston bootstrap timeout handling + unit tests, lazy-loaded CodeMirror 6 language packs in `Editor.js` fixing `EditorPage.test.js` timeout, enforced TOTP 2FA sign-in challenge (`SyncDev.MfaPending` cookie + `POST /api/auth/totp/challenge` + `amr=mfa` + UI prompt), pinned outbound webhook connections via `SocketsHttpHandler.ConnectCallback` against DNS-rebinding SSRF, cached `/public/status` DB probe (15s) with fixed-window rate limiting, and extracted all remaining JSX literal strings across `src/` into `messages/en.json` under `eslint-plugin-i18next`.
- **`docker compose -f deploy/compose.yaml config --quiet`:** **PASS**.
- **Live Aspire `full` stack verification:** Visual Studio `F5` run of `SyncDev.AppHost` with WSL2 cgroup v2 + `ollama/ollama:0.6.8` confirmed all 10 Aspire resources (`postgres`/`syncdev`, `redpanda`, `ollama`, `piston`, and all 5 `syncdev-*` .NET services) online simultaneously (`syncdev-gateway` serving on `https://localhost:64707`). *(Note: Piston language runtimes inside `piston_packages` and Ollama model weights in `syncdev-ollama` are pulled separately as needed.)*

- **Piston runtime/compile-limit fix (verified manually against local `localhost:2000`):** a fresh Piston has no runtimes, so every run returned "isolated execution service is temporarily unavailable". Installed `dotnet 5.0.201`, `python 3.12.0`, `node 20.11.1`, `java 15.0.2`, `gcc 10.2.0` into the `syncdev-piston` volume; Python and JavaScript executed correctly. C# hit Piston's default 10s compile limit, so `PISTON_COMPILE_TIMEOUT`/`PISTON_COMPILE_CPU_TIME=30000` were added to the AppHost and `deploy/compose.yaml`, and `SandboxOptions.CompileTimeoutMs` is now `30_000`. `PistonExecutionRunner` now logs sandbox rejections/failures via `LoggerMessage`. **The 30s C# compile has not yet been re-run end to end after the Piston container is recreated.**

---

## 8. Next Step

- Re-evaluate `Microsoft.Agents.AI` when its `.NET 10`-compatible extension alignment is desired.
- `/mcp` server with scoped, hashed PATs (`get_room_state`, `get_problem`, `list_checkpoints`, `run_code`, `run_visible_tests`, `propose_edit`, `create_checkpoint`, `search_knowledge`) + workspace MCP client allowlist + signed webhooks / `SyncDev.Integrations` workflows.

**Open follow-ups (execution):** (a) idempotent Piston runtime bootstrap on startup (AppHost + compose) instead of manual `POST /api/v2/packages`; (b) install the remaining runtimes (Go, Rust, PHP, Ruby, Kotlin, SQLite) and verify every language in `PistonExecutionRunner.LanguageSpecs`; (c) Piston's `dotnet` is 5.0 (newer C# features will not compile); (d) Gateway `ExecuteController` maps every gRPC failure to the same 503 message, which hides root causes.

Begin **Phase 7 — Agent Orchestration & Workflows** (`Microsoft.Agents.AI` / `ai_runs` + `ai_run_steps` durable workflow engine):
- Implement interviewer copilot, evidence panel fan-out + rubric scorecard drafter, debugging fix-and-verify loop, training tutor handoff, and session-close replay chapters/incident writer.
- 2026-12-14: Multi-file rooms backend: room-sync actions save-file/delete-file/list-files/get-file (edit permission, safe-path regex, 100k chars, max 20 files in service code; the Postgres CHECK-with-subquery was invalid and removed). Verified: 103 unit + 4 evals + 10 integration tests passed.
- 2026-12-14: Phase 8 step 1: PAT tokens (PatTokenService: sdpat_ prefix, SHA-256 only, constant-time, scopes, 90d max, revoke per workspace) + McpServerAllowlistEntity + migration AddPatAndMcpAllowlist. Verified: 116 unit + 4 evals + 10 integration passed.
