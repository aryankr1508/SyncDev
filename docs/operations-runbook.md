# SyncDev Operations Runbook

## 1. Database Migrations (`--migrate-only`)
Production disables startup migrations (`Database:MigrateOnStartup=false`). Run one-shot migrations before starting service replicas:
- `dotnet SyncDev.Gateway.dll --migrate-only` (`core` schema)
- `dotnet SyncDev.Execution.dll --migrate-only` (`execution` schema)
- `dotnet SyncDev.Intelligence.dll --migrate-only` (`ai` schema)
- `dotnet SyncDev.Knowledge.dll --migrate-only` (`knowledge` schema)
- `dotnet SyncDev.Integrations.dll --migrate-only` (`integrations` schema)

## 2. Backup & Restore Drill (PostgreSQL)
- **Logical backup:** `pg_dump -Fc -h <host> -U <user> -d syncdev -f syncdev_$(date -u +%Y%m%dT%H%M%SZ).dump`
- **Restore drill (isolated local container):**
  1. Start clean `pgvector/pgvector:pg17` container.
  2. Run `pg_restore --clean --if-exists -d syncdev <dump-file>`.
  3. Verify row counts across `core`, `execution`, `ai`, `knowledge`, and `integrations` schemas and run `/status`.

## 3. Read-Only Maintenance Mode
Set `Maintenance__ReadOnly=true` on `SyncDev.Gateway` and restart/reload.
- `GET /status` reports `status: "maintenance"` (`200 OK`).
- All `POST`/`PUT`/`PATCH`/`DELETE` requests return `503 Service Unavailable` with `errorCode: "MAINTENANCE_READ_ONLY"` and `correlationId`.

## 4. AI Provider Timeouts & Local Models
- Gateway → Intelligence chat/assist calls have a gRPC deadline of `AI__ChatDeadlineSeconds` (default `120`); a miss returns `504` with a correlation id.
- Each provider in the route chain gets `AI__ProviderTimeoutSeconds` (default `60`); on timeout/429/5xx the router tries the next route. When all fail, the user sees a reason per provider (never URLs or keys), e.g. `cloud fallback (…) is rate limited; local Ollama (…) model not found`.
- A fresh Ollama container has no models. Intelligence pulls `AI__OllamaAutoPullModels__N` in the background at startup (Aspire pulls `qwen2.5-coder:1.5b` + `7b`; Compose pulls `OLLAMA_CHAT_MODEL`, default `qwen2.5-coder:7b`). On small machines set `AppHost:PullLargeModels=false` (Aspire) or `OLLAMA_CHAT_MODEL=qwen2.5-coder:1.5b` (Compose). Manual alternative: `docker exec <ollama-container> ollama pull qwen2.5-coder:7b`.

## 5. Secret & Key Hygiene
- Never commit `.env.local` or real API keys (`NVIDIA_API_KEY`, `Services__InternalAuthKey`, `Integrations__SlackSigningSecret`).
- Rotate any leaked provider key immediately at the owning provider dashboard and update the secret store / `.env.local`.
