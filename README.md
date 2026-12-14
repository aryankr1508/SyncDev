# SyncDev

SyncDev is a replayable collaborative coding room and verified evaluation platform built with **ASP.NET Core 10 microservices**, **SignalR**, **gRPC**, **EF Core 10 (PostgreSQL + pgvector)**, **Redpanda/Kafka**, **isolated Piston sandboxes**, **Ollama / BYO AI Model Hub**, **MCP**, and a **React + CodeMirror 6 + Tailwind CSS** frontend.

## Architecture

```mermaid
flowchart LR
    Browser["React + CodeMirror 6 SPA"] -->|HTTPS / SignalR / MCP| Gateway["SyncDev.Gateway (MVC + SignalR + Reports)"]
    Gateway -->|gRPC + Service JWT| Execution["SyncDev.Execution"]
    Gateway -->|gRPC + Service JWT| Intelligence["SyncDev.Intelligence (Copilot, Agents, MCP)"]
    Gateway -->|gRPC + Service JWT| Knowledge["SyncDev.Knowledge (pgvector + FTS / Azure AI Search)"]
    Execution -->|Isolated Network| Piston["Piston Sandbox"]
    Gateway -->|Outbox -> Kafka| Redpanda["Redpanda (Kafka)"]
    Redpanda -->|Inbox Consumers| Knowledge
    Redpanda -->|Inbox Consumers| Integrations["SyncDev.Integrations (Webhooks + Slack)"]
    Gateway & Execution & Intelligence & Knowledge & Integrations --> Postgres[("PostgreSQL 17 + pgvector")]
```

## Services & Projects

- `services/SyncDev.Gateway`: Public entry point (`core` schema), room sync, SignalR `/hubs/room`, OIDC/Cookie + TOTP auth, workspaces, problems, scorecards, Razor reports, entitlements/metering, `/status`, `/mcp` proxy.
- `services/SyncDev.Execution`: Isolated code execution & SHA-256 verified evaluations (`execution` schema) over gRPC + Piston.
- `services/SyncDev.Intelligence`: BYO Model Hub, Copilot (Ask / Edit / Agent), durable `ai_runs` worker, `ProblemGeneratorWorkflow`, MCP server (`/mcp` with 8 PAT-scoped tools), SSRF-guarded MCP client (`ai` schema).
- `services/SyncDev.Knowledge`: Hybrid pgvector + full-text RRF search (`IKnowledgeSearch` with optional `AzureAiSearchService`) and Kafka ingestion (`knowledge` schema).
- `services/SyncDev.Integrations`: Signed `HMAC-SHA256` webhook dispatcher with exponential retries & DLQ + Slack slash/events handler (`integrations` schema).
- `shared/SyncDev.Client`: Typed `.NET` client SDK for Gateway REST & MCP APIs.
- `samples/AtsWebhookReceiver`: Sample minimal ASP.NET Core webhook consumer verifying `X-SyncDev-Signature-256`.
- `tools/SyncDev.Seed`: Local-only demo database seeder (refuses non-local Postgres hosts).

## Quickstart

Requirements: Node.js 20+, .NET SDK 10 (`global.json`), and Docker Desktop.

```bash
npm ci
npm run verify
dotnet restore SyncDev.slnx --locked-mode
dotnet build SyncDev.slnx -c Release --no-restore
dotnet test SyncDev.slnx -c Release --no-build --filter "Category!=Integration"
dotnet test tests/SyncDev.Evals/SyncDev.Evals.csproj -c Release --no-build
```

Run the full distributed stack locally with .NET Aspire:

```bash
dotnet run --project SyncDev.AppHost
# Or low-RAM mode (InMemory messaging, no Ollama/Piston):
dotnet run --project SyncDev.AppHost -- --AppHost:Profile=lite
```
