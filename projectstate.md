# SyncDev Project State (LLM-Readable Context Ledger)

> **Purpose:** Compact, factual source of truth for any AI agent or engineer resuming work on SyncDev. Record only verified files, symbols, contracts, decisions, and test results. Never store secrets or credentials here.

---

## 1. Status

- **Current Phase:** Phase 5 + Security & Trust Hardening Pass (**COMPLETE**)
- **Active Branch:** `Aryan/dotnet10-platform`
- **Production Stack:** Unified .NET 10 platform (`SyncDev.Gateway` serving Vite React SPA, OIDC/Cookie accounts, Multi-tenant Workspaces + Problem Library, SignalR `/hubs/room`, REST + Razor Shareable Reports, Copilot & Model Hub APIs; `SyncDev.Intelligence` gRPC + Model Hub + `Microsoft.Extensions.AI` router; `SyncDev.Execution` gRPC + Piston; `SyncDev.Integrations` / `Knowledge`).
- **Canonical Plan:** [plan.md](plan.md) (SyncDev v3 — .NET 10 Microservices + Kafka/Redpanda + gRPC + SignalR + AI/RAG/MCP; §11 SaaS/Embedded/Self-Hosted architecture)

---

## 2. Architecture Snapshot

- **Runtime & Build:** `.NET SDK 10.0.405`, `SyncDev.slnx`, CPM (`Directory.Packages.props`), lockfiles (`--locked-mode`), strict analyzers (`TreatWarningsAsErrors=true`), Node.js 20 + Vite `6.4.6` + Vitest `3.2.7`.
- **AI Intelligence & Copilot Stack (Phase 5):**
  - **`SyncDev.Intelligence` (`ai` schema):** `IntelligenceDbContext` (`provider_connections`, `model_routes`, `budgets`, `usage_ledger`, `copilot_threads`, `copilot_messages`, `ai_proposals`, `ai_runs`, `ai_run_steps`, `inbox_messages`) with `InitialIntelligenceSchema` migration and `IntelligencePostgresInboxStore`.
  - **Key Encryption & SSRF Guard:** `ApiKeyProtector` wraps ASP.NET Core `IDataProtectionProvider` for at-rest key encryption + write-only `MaskKey` (`sk-…abcd`). `SsrfUrlGuard` enforces HTTPS, DNS IP resolution, and RFC1918/loopback/link-local/CGNAT rejection (permitting HTTP only for allowlisted self-hosted Ollama hosts).
  - **Model Hub & Router:** `DefaultProviderAdapter` (`Microsoft.Extensions.AI` via `OllamaSharp 5.5.2`, `OpenAI 2.15.0` / compatible endpoints for Groq/Gemini/Azure OpenAI, and Anthropic Messages API) orchestrated by `ModelRouterService` (ordered fallback chain, `LocalModelsOnly` hard gate, monthly/room token budget caps, `UsageLedger`, GenAI `ActivitySource("SyncDev.Intelligence")` spans).
  - **Copilot & Snippet Anchoring:** Versioned prompt templates (`Prompts/*.md`), untrusted delimiter wrapping (`<syncdev_untrusted_code>` / `<syncdev_untrusted_output>`), `RoomPolicies.CanUseCopilotMode` enforcement (`hints-only` blocks Edit/Agent for non-hosts), and `SnippetAnchor.TryApplyHunks` (`SyncDev.Domain.Primitives`) anchoring `originalSnippet` cleanly across shifted lines with conflict (`409` stale) detection and pre-patch `ai-patch` undo snapshots.
  - **Frontend AI UX (`src/`):** `CopilotDrawer.js` (`[Ask | Edit]`, `[Private | Shared]` over SignalR `copilot-update`, slash chips, Model Hub settings, diff hunk `[Accept]` + undo), `Ctrl+K` inline edit bar, 300ms Ghost FIM suggestion (`Tab` accept / `Esc` dismiss), and `OutputPanel` `Fix with AI` chip.

---

## 3. File Map

- **Shared Primitives & Contracts:** `shared/SyncDev.Domain.Primitives/` (`SessionLimits`, `RoomEnums`, `RoomPolicies`, `SecretHasher`, `WorkspacePlans`, `SnippetAnchor`), `shared/SyncDev.Contracts/Protos/intelligence.proto`
- **Intelligence Service (`services/SyncDev.Intelligence/`):** `Program.cs`, `Data/IntelligenceDbContext.cs` (`InitialIntelligenceSchema`, `IntelligencePostgresInboxStore`, `Data/Entities/*`), `Security/` (`ApiKeyProtector`, `SsrfUrlGuard`), `Services/` (`PromptCatalog`, `ModelProviderAdapter`, `ModelRouterService`, `IntelligenceGrpcService`), `Prompts/*.md`
- **Gateway Extensions (`services/SyncDev.Gateway/`):** `Program.cs`, `appsettings.json`, `Services/RoomSyncService.cs` (`ApplyAiPatchAsync`, `AuthenticateRoomMemberAsync`), `Controllers/` (`CopilotController`, `ModelHubController` + Phase 1–4 controllers)
- **Frontend UI (`src/`):** `src/components/CopilotDrawer.js` (+ `.test.js`), `src/components/WorkspaceHeader.js`, `src/components/OutputPanel.js`, `src/Pages/EditorPage.js`, `src/utils/productApi.js`, `src/utils/signalrRoomTransport.js`
- **Tests:** `src/**/*.test.js` (18 Vitest files, 66 tests); `tests/SyncDev.UnitTests/` (51 tests incl. `IntelligenceAndCopilotTests`, `SecurityHardeningRegressionTests`); `tests/SyncDev.IntegrationTests/` (5 Testcontainers Postgres + Redpanda tests incl. `ExecutionPostgresIntegrationTests`, `RoomSyncPostgresIntegrationTests`, `IntelligencePostgresIntegrationTests`).

---

## 4. Architecture Decision Records (ADRs)

| ID | Decision | Alternatives Considered | Why Chosen | Files |
| :--- | :--- | :--- | :--- | :--- |
| **ADR-001..022** | *(Phases 0–4: 5-service boundaries, Kafka+Outbox+Inbox, gRPC, schema isolation, Piston, SHA-256 evals, Vite SPA into `Gateway/wwwroot`, `$0/month` Compose `--migrate-only`, Cookie/OIDC auth, tenant `ITenantAccessor`, Razor reports)* | — | — | `plan.md`, `Gateway/` |
| **ADR-023** | Gateway remains public entry point enforcing role/`ai_policy` & `SnippetAnchor` patch commits (`ai-patch` + pre-patch snapshot), calling `SyncDev.Intelligence` over gRPC (`http://syncdev-intelligence`) | Direct browser calls to `Intelligence` or letting LLM responses write room state directly | Keeps auth, rate limits, room locking, SignalR broadcasts, and untrusted code boundaries enforced in one place with atomic undo history | `CopilotController.cs`, `RoomSyncService.cs`, `Program.cs` |
| **ADR-024** | Envelope-encrypt BYO API keys with ASP.NET Data Protection (`ApiKeyProtector`) and validate URLs with DNS-resolving `SsrfUrlGuard` before outbound calls | Storing keys in plaintext/env vars or trusting unvalidated custom URLs | Supports multi-tenant SaaS & self-hosted Ollama securely while blocking SSRF to cloud metadata / private RFC1918 networks | `ApiKeyProtector.cs`, `SsrfUrlGuard.cs` |
| **ADR-025** | Versioned `.md` prompts (`PromptCatalog`) + explicit `<syncdev_untrusted_*>` delimiters + `ModelRouterService` fallback chain with hard `LocalModelsOnly` & token budget enforcement | Hardcoded string prompts or direct provider SDK calls per feature | Centralizes prompt injection boundaries, GenAI OTel tracing, token cost governance, and seamless cloud-to-Ollama failover | `PromptCatalog.cs`, `ModelRouterService.cs` |
| **ADR-026** | Internal service-to-service HS256 JWTs (`ServiceJwtAuth` + `UseServiceJwtProtection`) with isolated `piston_sandbox` Docker network | Unauthenticated internal HTTP/gRPC endpoints on shared Docker bridge | Prevents container/lateral callers (including Piston) from calling Execution/Intelligence RPCs directly | `ServiceJwtAuth.cs`, `Execution/Program.cs`, `Intelligence/Program.cs`, `deploy/compose.yaml` |
| **ADR-027** | DB-backed ASP.NET Data Protection keys (`core.data_protection_keys`, `ai.data_protection_keys`), `AuditLogEntity`, fail-closed EF tenant query filters, and `FOR UPDATE SKIP LOCKED` outbox batching inside EF execution strategy | Ephemeral in-memory key rings, fail-open `WorkspaceId == null` filters, unlocked outbox scans | Survives redeploys without invalidating encrypted cookies/BYO keys, guarantees tenant isolation, and allows multi-replica outbox safety | `CoreDbContext.cs`, `IntelligenceDbContext.cs`, `OutboxRelayHostedService.cs` |
| **ADR-028** | Server-verified-only evaluations (public `"test-run"` rejected `403`, 30s evaluation deadline, hidden rows redacted), server-stored `GetProposal` hunks, OIDC `(provider, subject)` + `email_verified` linking, config-only `AllowlistedLocalHosts`, and SSRF `ConnectCallback` | Client-supplied `test-run` counts, client-supplied apply hunks, email-only OIDC matching, auto-redirect DNS-rebindable `HttpClient` | Preserves tamper-evident report integrity, prevents account/proposal spoofing, and blocks DNS-rebinding & 302 metadata SSRF | `RoomSyncService.cs`, `ReplayController.cs`, `CopilotController.cs`, `WorkspaceContextService.cs`, `SsrfUrlGuard.cs` |

---

## 5. Active Contracts & Limits

- **Gateway AI & Model Hub REST:**
  - `GET /api/rooms/{roomId}/copilot/messages`, `POST /api/rooms/{roomId}/copilot/chat`, `POST /api/rooms/{roomId}/copilot/assist`, `POST /api/rooms/{roomId}/copilot/apply`
  - `GET /api/workspaces/{workspaceId}/ai`, `POST/DELETE /api/workspaces/{workspaceId}/ai/providers`, `POST /api/workspaces/{workspaceId}/ai/providers/test`, `PUT /api/workspaces/{workspaceId}/ai/routes`, `PUT /api/workspaces/{workspaceId}/ai/budget`
- **SignalR:** `copilot-update` (shared room thread events), `code-change` (`origin: "+ai-apply"`), `session-state`
- **Intelligence gRPC (`IntelligenceGrpc`):** `Chat` (streaming), `Assist`, `ListModelHub`, `SaveProvider`, `DeleteProvider`, `TestProvider`, `SaveModelRoute`, `SaveBudget`, `ListThreadMessages`, `UpdateProposalStatus`
- **Database Schemas:** `core`, `execution`, `integrations`, `ai`

---

## 6. Security & Mode Invariants

1. **Hidden tests (`is_hidden = true`)** never reach non-hosts (`ProblemsController` viewers redacted, `ReplayController` returns `hiddenPassed`/`hiddenTotal` aggregates only without per-test rows or `testsSha256`) or AI prompts/proposals/RAG chunks/logs; public `"test-run"` is rejected (`403`) so verified scores originate solely from server `ExecutionGrpc.Evaluate` (`30s` deadline).
2. **AI never writes code directly:** `CopilotController.Apply` loads server-persisted proposals via `GetProposal` (ignoring client-supplied hunks), requires `canEdit(role, editPolicy)` + explicit user acceptance + `SnippetAnchor` verification (`409 Conflict` if stale).
3. **BYO keys & auth state persist safely:** `ApiKeyProtector` encrypts with DB-backed Data Protection key rings (`core`/`ai.data_protection_keys`) and throws on corrupt keys; keys are masked (`sk-…xxxx`) on read, never logged or emitted to Kafka/OTel.
4. **SSRF, Auth & Tenant Policy:** `SsrfUrlGuard` disables redirects, validates resolved IPs in `SocketsHttpHandler.ConnectCallback`, and uses config-only `AI:AllowlistedLocalHosts`; `LocalModelsOnly` hard-refuses cloud routes; OIDC resolves `(provider, subject)` first and links email only when `email_verified=true`; EF tenant filters fail closed; `Origin` CSRF + `Services:InternalAuthKey` JWTs protect Gateway & gRPC services; Piston sits on an isolated `piston_sandbox` internal network.
5. **Interview `hints-only` policy & SignalR hardening:** blocks `Edit` / `Agent` / `inline-edit` / `fix-chip` for non-hosts, randomizes untrusted prompt fence nonces, removes disconnected SignalR connections from groups, rate-limits hub invocations (`240/min`), and broadcasts lightweight `code-change` deltas without storing plaintext client tokens in hub state.

---

## 7. Verification & Caveats

- **`npm run verify` (`vitest run && vite build`):** **PASS** (`18 test files, 66 passed`; 500 modules built into `services/SyncDev.Gateway/wwwroot`).
- **`dotnet build SyncDev.slnx --no-restore -c Release --disable-build-servers`:** **PASS** (12 projects, 0 Warnings, 0 Errors).
- **`dotnet test SyncDev.slnx --no-build -c Release --filter "Category!=Integration"`:** **PASS** (`51 passed, 0 failed, 0 skipped` incl. `SecurityHardeningRegressionTests`).
- **`dotnet test SyncDev.slnx --no-build -c Release --filter "Category=Integration"`:** **PASS** (`5 passed, 0 failed` incl. `ExecutionPostgresIntegrationTests`, `RoomSyncPostgresIntegrationTests`, `IntelligencePostgresIntegrationTests`).
- **`docker compose -f deploy/compose.yaml config --quiet`:** **PASS**.

---

## 8. Next Step

Begin **Phase 6 — Knowledge Service (RAG)**:
- Implement `SyncDev.Knowledge` (`knowledge` schema + EF Core `KnowledgeDbContext` with `Pgvector.EntityFrameworkCore`, `vector(768)` HNSW cosine index + PostgreSQL `tsvector` GIN full-text index).
- Heading-aware markdown & symbol-aware code chunker, ingestion pipeline (via Kafka `room.events` / API uploads with file validation outside web root — never indexing hidden tests!), hybrid Reciprocal Rank Fusion (RRF) search with **SQL-level `workspace_id` / `visibility` / `scope` security filters BEFORE ranking**, `KnowledgeGrpc` RPCs, `@docs` citation integration in Copilot Ask mode, and Knowledge Base UI.
