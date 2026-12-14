# SyncDev Architecture Decision Records (ADR Index)

Canonical index of architecture decisions recorded across `projectstate.md` and `plan.md`.

| ID | Decision Summary | Primary Files |
| :--- | :--- | :--- |
| **ADR-001..022** | 5-service boundaries, transactional outbox/inbox over Redpanda/Kafka, gRPC + Protobuf, schema-per-service isolation, Piston sandbox, SHA-256 verified evaluations, SPA bundled in `Gateway/wwwroot`, `$0/month` Compose + `--migrate-only`, Cookie/OIDC auth, fail-closed `ITenantAccessor`, Razor reports | `plan.md`, `services/SyncDev.Gateway/`, `deploy/compose.yaml` |
| **ADR-023..025** | Gateway enforces role/`ai_policy` & `SnippetAnchor` patch commits; `ApiKeyProtector` + `SsrfUrlGuard`; versioned `.md` prompts + randomized untrusted fences + `ModelRouterService` fallback | `CopilotController.cs`, `ApiKeyProtector.cs`, `SsrfUrlGuard.cs`, `ModelRouterService.cs` |
| **ADR-026..028** | Service-to-service HS256 JWTs + isolated `piston_sandbox` network; DB-backed Data Protection key rings; server-verified-only evaluations & OIDC `(provider, subject)` + `email_verified` linking | `ServiceJwtAuth.cs`, `CoreDbContext.cs`, `RoomSyncService.cs`, `WorkspaceContextService.cs` |
| **ADR-029..031** | `SyncDev.Knowledge` SQL-level `workspace_id`/`visibility` filtering before RRF; AppHost `UserSecretsId` + Piston volume + Vite RegExp ignore; durable `ai_runs` worker with `FOR UPDATE SKIP LOCKED` leases | `HybridSearchService.cs`, `SyncDev.AppHost/`, `AiRunWorker.cs` |
| **ADR-032** | Multi-file rooms (`core.room_files`) with safe relative path validation, `100k` char limit, 20-file room cap, and CodeMirror 6 + `FileTreePanel` UI | `RoomSyncService.cs`, `Editor.js`, `FileTreePanel.js` |
| **ADR-033** | Scoped SHA-256 PATs (`sdpat_`), `/mcp` JSON-RPC 2.0 server bridged via Gateway internal JWT endpoints, and SSRF-guarded remote MCP client with write-tool approval gates | `PatTokenService.cs`, `McpServerService.cs`, `McpClientService.cs`, `InternalMcpController.cs` |
| **ADR-034** | Real `SyncDev.Integrations` webhook dispatcher (`HMAC-SHA256`, exponential backoff, DLQ) + Slack signature verification + `SyncDev.Client` + `AtsWebhookReceiver` + `azure.yaml` | `WebhookService.cs`, `SlackIntegrationService.cs`, `SyncDev.Client/`, `AtsWebhookReceiver/` |
| **ADR-035** | SaaS entitlements (`PlanCatalogEntitlementService`), daily `usage_meters`, TOTP 2FA (`TotpService`), read-only maintenance switch (`Maintenance:ReadOnly`), `IKnowledgeSearch` pluggable adapter, and exact-pinned design-token/i18n UI foundation | `EntitlementAndMeteringService.cs`, `TotpService.cs`, `IKnowledgeSearch.cs`, `src/ui/`, `src/i18n/` |
