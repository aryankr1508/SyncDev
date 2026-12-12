# SyncDev Project State (LLM-Readable Context Ledger)

> **Purpose:** Compact, factual source of truth for any AI agent or engineer resuming work on SyncDev. Record only verified files, symbols, contracts, decisions, and test results. Never store secrets or credentials here.

---

## 1. Status

- **Current Phase:** Phase 4 — Product Core (**COMPLETE**)
- **Active Branch:** `Aryan/dotnet10-platform`
- **Production Stack:** Unified .NET 10 platform (`SyncDev.Gateway` serving the Vite-built React SPA, OIDC/Cookie accounts, Multi-tenant Workspaces + Problem Library, SignalR `/hubs/room`, REST + Razor Shareable Reports, `SyncDev.Execution` gRPC + Piston, `SyncDev.Integrations` / `Intelligence` / `Knowledge`).
- **Canonical Plan:** [plan.md](plan.md) (SyncDev v3 — .NET 10 Microservices + Kafka/Redpanda + gRPC + SignalR + AI/RAG/MCP; §11 SaaS/Embedded/Self-Hosted architecture)

---

## 2. Architecture Snapshot

- **Runtime & Build:** `.NET SDK 10.0.405`, `SyncDev.slnx`, CPM (`Directory.Packages.props`), lockfiles (`--locked-mode`), strict analyzers (`TreatWarningsAsErrors=true`), Node.js 20 + Vite `6.4.6` + Vitest `3.2.7`.
- **Accounts, Workspaces & SaaS Foundations (Phase 4):**
  - Cookie authentication (`SyncDev.Auth`, `HttpOnly`, `SameSite=Lax`, `401` on API calls) + optional OpenID Connect (`Auth:Oidc:*`) + dev/local sign-in (`POST /api/auth/dev-login` gated by Development or `Auth:AllowLocalDevLogin`).
  - Workspaces (`workspaces`, `workspace_members`) with plan tiers (`Free`, `Pro`, `Team`, `Enterprise`, `Platform`) enforced via `PlanCatalog` quotas.
  - Tenant isolation: `ITenantAccessor` (`ScopedTenantAccessor`) + EF Core global query filters on `ProblemEntity`, `ProblemFileEntity`, and `ProblemTestEntity` scoped to `CurrentWorkspaceId`.
  - Problem Library (`problems`, `problem_files`, `problem_tests`): workspace-authored problems with visible & hidden tests and starter code; `launch-room` seeds a live `RoomEntity` and `RoomTestEntity` set with unguessable `hostKey`/`clientToken`.
  - Host Scorecards & Signed Reports: `ScorecardEntity` (1-5 ratings, recommendation, cited replay event IDs, sign-off) + `ReportShareEntity` (SHA-256 `SecretHasher` token hash, expiring TTL) rendered at `GET /reports/{roomId}` (`Views/Reports/RoomReport.cshtml`, print/PDF friendly, zero raw hidden-test exposure).
- **Frontend Delivery & UI (`src/`):** `WorkspaceHubBar` on `Home.js` (sign-in + Problem Library + Start Room), enhanced `SessionLabPanel.js` (`TimelineTab` auto-play replay scrubber + event-type filter pills; `ReportTab` Host Evaluation Scorecard + signed report share link).

---

## 3. File Map

- **Shared Primitives:** `shared/SyncDev.Domain.Primitives/` (`SessionLimits`, `RoomEnums`, `RoomPolicies`, `SecretHasher`, `WorkspacePlans`)
- **Gateway Data & Migrations:** `services/SyncDev.Gateway/Data/` (`CoreDbContext`, `ITenantAccessor`, migrations `InitialCoreSchema` & `AddProductCoreSchema`, entities: `Room*`, `OutboxMessageEntity`, `UserEntity`, `Workspace*`, `Problem*`, `ScorecardEntity`, `ReportShareEntity`)
- **Gateway Controllers & Services:** `AuthController`, `WorkspacesController`, `ProblemsController`, `ScorecardsController`, `ReportsController` (`Views/Reports/RoomReport.cshtml`), `RoomSyncController`, `ExecuteController`, `ReplayController`, `PlatformController`, `WorkspaceContextService`, `RoomSyncService`
- **Frontend UI & Helpers:** `src/utils/productApi.js` (+ `.test.js`), `src/components/WorkspaceHubBar.js`, `src/components/SessionLabPanel.js`, `src/Pages/Home.js`, `src/Pages/EditorPage.js`, `src/utils/signalrRoomTransport.js` (+ `.test.js`)
- **Tests:** `src/**/*.test.js` (17 Vitest files, 64 tests); `tests/SyncDev.UnitTests/` (39 tests incl. `ProductCoreTests`); `tests/SyncDev.IntegrationTests/` (4 Testcontainers Postgres + Redpanda tests).

---

## 4. Architecture Decision Records (ADRs)

| ID | Decision | Alternatives Considered | Why Chosen | Files |
| :--- | :--- | :--- | :--- | :--- |
| **ADR-001..019** | *(Phases 0–3: 5-service boundaries, Kafka+Outbox+Inbox, gRPC, schema-per-service Postgres, Piston isolation, SHA-256 server evals, trusted `ForwardedHeaders`, Vite 6 SPA into `Gateway/wwwroot`, `$0/month` Caddy+Compose `--migrate-only` stack)* | — | — | `plan.md`, `deploy/`, `Program.cs` |
| **ADR-020** | Scoped `ITenantAccessor` + EF Core global query filters on `Problem*` entities; `RoomEntity.WorkspaceId` & `ProblemId` kept nullable | Separate database per tenant; mandatory workspace auth for all rooms | Preserves zero-friction anonymous rooms while strictly enforcing tenant isolation on workspace problem assets | `CoreDbContext.cs`, `ITenantAccessor.cs`, `ProblemsController.cs` |
| **ADR-021** | Cookie + optional OIDC auth with `AuthController.DevLogin` returning freshly built authenticated user payload directly | JWT bearer tokens in `localStorage`; redirecting unauthenticated `/api/*` calls to HTML login | Keeps session cookies `HttpOnly` + CSRF-safe (`SameSite=Lax`), supports enterprise OIDC cleanly, and avoids browser token XSS exposure | `Program.cs`, `AuthController.cs` |
| **ADR-022** | Server-rendered Razor `RoomReport.cshtml` authorized via host key, workspace membership, or `SecretHasher.FixedTimeEquals` share token | Client-only React report generation or unauthenticated public report URLs | Guarantees hidden test inputs/expected outputs stay stripped server-side and enables clean browser print/PDF export | `ReportsController.cs`, `RoomReport.cshtml`, `ScorecardsController.cs` |

---

## 5. Active Contracts & Limits

- **Auth & Workspaces:** `GET /api/auth/me`, `GET /api/auth/login/oidc`, `POST /api/auth/dev-login`, `POST /api/auth/logout`, `GET/POST /api/workspaces`, `GET /api/workspaces/{workspaceId}`
- **Problems:** `GET/POST /api/problems?workspaceId=...`, `GET/DELETE /api/problems/{problemId}?workspaceId=...`, `POST /api/problems/{problemId}/launch-room?workspaceId=...`
- **Scorecards & Reports:** `GET/PUT /api/rooms/{roomId}/scorecard`, `POST /api/rooms/{roomId}/report-share`, `GET /reports/{roomId}?token=...`
- **Room & Execution:** `/api/room-sync`, `/hubs/room`, `POST /api/execute`, `POST /api/rooms/{roomId}/evaluate`, `GET /api/rooms/{roomId}/replay`, `ExecutionGrpc`

---

## 6. Security & Mode Invariants

1. **Hidden tests (`is_hidden = true`)** never reach non-hosts via REST, SignalR, evaluation responses, Razor reports, LLM prompts, RAG chunks, MCP tools, Kafka payloads, or logs.
2. **Cross-tenant isolation:** Workspace endpoints require `WorkspaceMembers` membership check plus EF global query filter on `WorkspaceId`.
3. **Shareable report tokens** store only SHA-256 hashes, expire within `RoomRetentionDays` (7 days max), and are verified with `CryptographicOperations.FixedTimeEquals`.
4. **No secrets in repo:** `.env`, real OIDC secrets, and local `deep-research-report.md` stay untracked/excluded.

---

## 7. Verification & Caveats

- **`npm run verify` (`vitest run && vite build`):** **PASS** (`17 test files, 64 passed`; 499 modules built into `services/SyncDev.Gateway/wwwroot`).
- **`dotnet build SyncDev.slnx --no-restore -c Release --disable-build-servers`:** **PASS** (12 projects, 0 Warnings, 0 Errors).
- **`dotnet test SyncDev.slnx --no-build -c Release --filter "Category!=Integration"`:** **PASS** (`39 passed, 0 failed, 0 skipped`).
- **`dotnet test SyncDev.slnx --no-build -c Release --filter "Category=Integration"`:** **PASS** (`4 passed, 0 failed` — Testcontainers Postgres w/ `AddProductCoreSchema` + Redpanda).

---

## 8. Next Step

Begin **Phase 5 — Intelligence + Copilot**:
- Implement `SyncDev.Intelligence` (`ai` schema + EF Core `IntelligenceDbContext`, ASP.NET Data Protection key encryption + write-only masks, SSRF DNS/IP guard on BYO base URLs, `Microsoft.Extensions.AI` model router + fallback chain for Ollama / OpenAI / Anthropic / Gemini / Groq / Azure OpenAI + usage ledger/budgets).
- Expose gRPC (`IntelligenceGrpc`: Chat Ask, Structured Edit anchored by `originalSnippet`, FIM ghost completion, Ctrl+K inline edit, Fix chip) + Gateway YARP/SignalR Copilot drawer (`Ask | Edit`, private/shared threads, per-hunk Accept/Reject with `baseRevision` conflict handling, `+ai-apply` undo, `ai_policy` role gating, OpenTelemetry GenAI attributes, and initial evals).
