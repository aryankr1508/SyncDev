# SyncDev

A replayable collaborative engineering room built with React (Vite), Tailwind CSS, CodeMirror, ASP.NET Core 10 microservices, SignalR, gRPC, EF Core 10 (PostgreSQL + pgvector), Redpanda/Kafka, and isolated Piston sandboxes.

## Features

- Private rooms with unguessable host credentials (`CryptographicOperations.FixedTimeEquals`)
- Host, participant, and observer roles with live permission changes and session-takeover protection
- Real-time SignalR synchronization (`/hubs/room`) with HTTP `/api/room-sync` fallback
- Server-verified evaluation via `SyncDev.Execution` gRPC + Piston (`SHA-256` code/test hashes, hidden-test redaction) across Python, Java, C, C++, C#, JavaScript, TypeScript, Go, Rust, PHP, Ruby, and SQLite SQL, plus fast in-browser JS execution
- Named checkpoints, full event timeline replay (`/api/rooms/{roomId}/replay`), and host-only source restore
- Interview, training, and debugging room modes (`src/session/modes.js`) with downloadable Markdown reports
- Transactional outbox/inbox messaging (`Confluent.Kafka` / Redpanda + `InMemory` lite profile) and OpenTelemetry instrumentation via .NET Aspire

## Run locally

Requirements: Node.js 20, .NET SDK 10 (`global.json`), and Docker Desktop (for Postgres/Redpanda/Piston).

```bash
npm ci
npm run verify
dotnet run --project SyncDev.AppHost
# Low-RAM local profile (InMemory messaging, no Ollama):
dotnet run --project SyncDev.AppHost -- --AppHost:Profile=lite
```

For Vite hot-reload frontend development against a running Gateway (`localhost:5001`):

```bash
npm start
```

## Verification commands

- `npm run verify` — runs Vitest unit suite and builds the Vite bundle into `services/SyncDev.Gateway/wwwroot`
- `dotnet build SyncDev.slnx -c Release` — builds all services, contracts, Aspire AppHost, and tests (`TreatWarningsAsErrors`)
- `dotnet test SyncDev.slnx -c Release --filter "Category!=Integration"` — runs .NET unit & endpoint contract tests
- `dotnet test SyncDev.slnx -c Release --filter "Category=Integration"` — runs Testcontainers Postgres + Redpanda integration tests

## Deployment

See [deploy/README.md](deploy/README.md) for the single-VM Caddy + Docker Compose stack (`deploy/compose.yaml`) and Azure Container Apps Bicep template (`deploy/azure/main.bicep`).
