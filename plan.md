# SyncDev v3 — AI-Native Engineering Rooms on .NET 10 Microservices

> **Product:** SyncDev is the place teams **interview, teach and debug code together, with AI as a first-class participant**. AI chat can change code, suggestions appear as you type, agents fix and verify bugs, and every human and AI action is recorded, verified and replayable.
>
> **Platform:** .NET 10 services. The user-facing gateway is ASP.NET Core 10 MVC. Every service uses EF Core 10. Kafka is the event backbone, gRPC handles synchronous service calls, and SignalR handles real-time updates. Ollama runs local models, any provider works through bring-your-own-key, and the stack includes RAG, multi-agent workflows and MCP.
>
> **Career goal:** show forward-deployed-engineer skills. That means designing distributed .NET systems, plugging AI into them safely, and integrating with the customer's own stack, identity, models and tools.

---

## 0. Changes from v2

| Topic | v2 | v3 | Why |
| :--- | :--- | :--- | :--- |
| Architecture | Modular monolith | **5 .NET services split along real boundaries + Kafka (Redpanda locally) + gRPC** | Each split has a reason: untrusted-code isolation, long-running AI work, CPU-heavy indexing and outbound delivery scale and fail independently |
| AI chat | Single propose-edit endpoint | **Room Copilot**: Ask, Edit and Agent chat modes; `@` context; `/` commands; per-hunk accept/reject; shared or private threads | The feature users notice first |
| Suggestions | Ghost hint | **Ghost completions + Ctrl+K inline edit + proactive "fix this error" chips** | Editor-native AI, the way Cursor and Copilot users expect |
| Models | Per-workspace override | **Model Hub**: paste a key, test the connection, pick models per task, set fallbacks and budgets | Bring-your-own-model is a product feature, not just config |
| Product | Problems, workspaces, replay | **Plus** replay chapters, live interviewer copilot, AI problem generator, multi-file projects, skill portfolios, GitHub import, Slack/Teams | Features people will tell others about (§2) |

---

## 1. Microservices + Kafka: the honest trade-off

**Recommendation: yes, but split along real boundaries, not one service per table.** Interviewers will ask "why microservices?", and "because Kafka is cool" is the wrong answer. These are the right answers:

| Boundary | Why it is a separate service |
| :--- | :--- |
| **Execution** | Runs untrusted code. Its blast radius, scaling and network rules (sandbox host, no egress) differ completely from the web tier |
| **Intelligence (AI)** | Long LLM calls (seconds to minutes), agent workflows, token budgets, provider keys. It must not tie up the real-time gateway's threads or memory, and it scales on a different signal |
| **Knowledge (RAG)** | Embedding and indexing are CPU-heavy batch work and naturally event-driven (re-index when a problem or document changes) |
| **Integrations** | Outbound webhooks, Slack/Teams and ATS calls depend on third parties, so they need retries, dead-letter queues and isolation from customer outages |
| **Gateway (MVC)** | Owns the user experience: auth, rooms, workspaces, problems, real-time collaboration, reports. **It stays one service.** Splitting rooms, users and problems apart would add distributed-transaction pain for no gain |

**Costs we accept, and how we contain them:**
- *Operational overhead:* Aspire runs all 5 services and the infrastructure with one command, with a shared dashboard for traces.
- *Distributed data:* one Postgres instance with a **schema per service**. Each service has its own `DbContext` and migrations, and there are no cross-schema joins.
- *Consistency:* **transactional outbox → Kafka** and an **idempotent inbox** in consumers. No distributed transactions.
- *Local resource use:* `Messaging:Transport=InMemory` for unit tests and a "lite" laptop profile. Kafka (Redpanda) for integration tests, Aspire and production.

**What Kafka is NOT used for:** keystroke-level collaboration. Real-time editing stays on **SignalR** (milliseconds). Kafka carries **domain events** (revisions, runs, AI steps, session lifecycle): durable, ordered per room, replayable. Kafka's log becomes the backbone for replay, analytics and integrations.

---

## 2. Product: features that make people say "wow"

### Tier 1: headline features (launch with these)
1. **Room Copilot (AI chat that edits code)**, shown in §4.1.
   - **Ask:** questions grounded in your code, output, tests and knowledge base.
   - **Edit:** "convert this to use a hash map" returns diff hunks that you accept or reject one at a time.
   - **Agent:** "make the failing tests pass". The agent plans, edits, runs, tests and iterates, then shows **Passed 6/6** before you accept anything.
   - **Shared threads** let the whole room watch the AI work. **Private threads** stay personal. Every applied change can be undone and appears on the timeline.
2. **Editor-native AI.**
   - Ghost completions while typing.
   - **Ctrl+K** on a selection opens an inline prompt and shows the diff in place.
   - **Fix chips:** when a run fails, a "Fix with AI" chip appears next to the stack trace line.
   - Hover "explain this" on any symbol or error.
3. **Model Hub (bring your own model).**
   - Paste an API key (OpenAI, Anthropic, Azure OpenAI, Gemini, Groq, OpenRouter, any OpenAI-compatible endpoint), or point at your own Ollama.
   - Click **Test**, choose models per task (chat, edit, agent, completion), set a fallback chain and a monthly budget, and see live cost per room.
   - Free built-in models when no key is set.
4. **AI-aware interviews.**
   - The host sets the candidate's AI policy: `off`, `hints-only`, `copilot` or `agent`.
   - The interviewer gets a **live copilot side panel** (host-only). It suggests follow-up questions from what the candidate is doing ("they used O(n²); ask about scaling to 10⁶") and tracks rubric coverage.
   - The report shows **how** the candidate used AI: prompts, what they accepted, what they verified.
5. **Replay with AI chapters.** Scrub through the session like a video. AI adds chapters ("Brute force → TLE → switched to two pointers → edge case bug → fixed") and you click a chapter to jump to that moment. Evidence reports link straight to replay moments.
6. **Verified evaluation.** The server runs hidden tests in an isolated sandbox. Results are cryptographically tied to the exact code and test set and labeled **Verified**. The candidate can't fake them and never sees hidden inputs.

### Tier 2: platform depth (after launch)
7. **AI problem generator.** "Medium sliding-window problem, C# and Python, 10 edge-case tests." The generator writes a statement, starter code, a reference solution and tests, **validates them by running the reference solution in the sandbox**, then saves to the library after host review.
8. **Multi-file projects.** A file tree, several files per room, and project templates (Console C#, ASP.NET minimal API, Python package). Much closer to real work than single-file puzzles.
9. **Debug from GitHub.** Paste an issue or repo URL. The debugging room imports the reproduction through the GitHub MCP server, and the Fix & Verify agent takes it from there.
10. **Training paths.** The tutor tracks mastered concepts and weak spots across sessions, builds the next exercise adaptively, and adds an "explain-back" check where the learner explains their code and AI assesses understanding.
11. **Skill portfolio links.** Candidates and learners can (opt-in) publish a verified replay plus results as a shareable proof-of-skill page. This drives growth because every share advertises SyncDev.

### Tier 3: enterprise and ecosystem
12. **Slack/Teams app:** `/syncdev room`, results posted to the channel, an incident-room handoff.
13. **ATS and webhooks:** scorecards pushed to the hiring system. Public API and generated .NET client.
14. **MCP everywhere:** Claude Desktop, VS Code or Antigravity can join a live room as an assistant. SyncDev agents use external MCP tools (Microsoft Learn docs, GitHub).
15. **Team analytics:** interview funnel, average time to solve, AI usage patterns, training progress per cohort.
16. **Enterprise controls:** SSO (OIDC), AI data policy (choose "local models only" to keep code inside your own servers), audit log export.

---

## 3. Architecture

### 3.1 Topology
```text
                          Browser (React SPA)          AI IDEs (MCP)         Slack / ATS / customer systems
                                 │ HTTPS + SignalR WebSocket   │                         ▲  webhooks
                                 ▼                             ▼                         │
┌──────────────────────────── SyncDev.Gateway (ASP.NET Core 10 MVC) ────────────────────────────┐
│ Auth (Identity + OIDC) · Rooms · Workspaces · Problems · Replay · Reports (Razor) · RoomHub   │
│ YARP reverse proxy → /mcp (Intelligence) · BFF for SPA · rate limiting · antiforgery          │
└───────┬───────────────────────┬───────────────────────────┬───────────────────────────────────┘
        │ gRPC (sync)           │ gRPC streaming (chat)     │ outbox → Kafka (events)
        ▼                       ▼                           ▼
┌─────────────────┐   ┌──────────────────────────┐   ┌───────────────────────── Kafka / Redpanda ─────────────────────────┐
│ SyncDev.        │   │ SyncDev.Intelligence     │   │ room.events · execution.requests/results · ai.run-events ·        │
│ Execution       │   │ Copilot chat · Assist ·  │   │ knowledge.ingest · integration.events · *.dlq                      │
│ Run · Evaluate  │◄──┤ Agents · Model Hub ·     │   └──────┬──────────────────────┬──────────────────────┬──────────────┘
│ (Piston runner) │   │ MCP server/client        │          ▼                      ▼                      ▼
└─────────────────┘   └────────────┬─────────────┘   SyncDev.Knowledge      SyncDev.Integrations    Gateway consumers
                                   │ IChatClient      (ingest · hybrid       (webhooks · Slack ·     (push AI/run events
                                   ▼                   search via gRPC)       Teams · ATS)            to SignalR)
                   Ollama │ OpenAI │ Anthropic │ Azure OpenAI │ Gemini │ Groq │ OpenRouter (BYO)

All services → PostgreSQL 17 + pgvector (schema per service) · OpenTelemetry → Aspire dashboard / OTLP
```

### 3.2 Services

| Service | Kind | Owns (Postgres schema) | Exposes | Consumes | Produces |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Gateway** | ASP.NET Core 10 MVC + SignalR | `core`: users, workspaces, rooms, clients, room_events, tests, problems, revisions, scorecards | REST/MVC, `/hubs/room`, Razor reports, YARP routes | `execution.results`, `ai.run-events` (fan-out to SignalR) | `room.events` |
| **Execution** | Worker + gRPC | `execution`: evaluations, run_logs | gRPC `Run`, `Evaluate` | `execution.requests` | `execution.results` |
| **Intelligence** | gRPC + MCP (HTTP) + worker | `ai`: provider_connections, model_routes, threads, messages, ai_runs, steps, proposals, budgets | gRPC `Chat` (server streaming), `Assist`, `StartRun`; `/mcp` | `room.events` (context cache, chapters), `execution.results` | `ai.run-events` |
| **Knowledge** | gRPC + worker | `knowledge`: documents, chunks (vector + tsvector) | gRPC `Search` | `knowledge.ingest`, `room.events` (session closed → opt-in incident index) | `knowledge.indexed` |
| **Integrations** | Worker + small API | `integrations`: api_keys, webhook_subscriptions, deliveries, slack_installs | Webhook management API (via Gateway) | `room.events`, `ai.run-events`, `execution.results` | external HTTP |

Shared projects: `SyncDev.Contracts` (Protobuf for gRPC + event schemas), `SyncDev.ServiceDefaults` (OTel, health, resilience, auth), `SyncDev.Messaging` (outbox/inbox, Kafka producer/consumer base, InMemory transport), `SyncDev.AppHost` (Aspire).

### 3.3 Communication rules
- **Sync (gRPC):** for when the user is waiting, e.g. chat token streaming (Intelligence → Gateway → SignalR) and run code. Deadlines, retries and circuit breakers come from `Microsoft.Extensions.Http.Resilience`.
- **Async (Kafka):** for "something happened", e.g. revisions, run results, AI steps, session closed. **Key = `roomId`**, which gives per-room ordering.
- **Outbox in every producer** (same DB transaction as the state change) and a relay to Kafka. **Inbox in every consumer** (`message_id` uniqueness) for exactly-once *effects* on top of at-least-once delivery.
- **Topic naming** is `syncdev.<domain>.<event>.v<N>`. Each topic has a `.dlq` topic. Schemas are versioned Protobuf in `SyncDev.Contracts`, with Redpanda's built-in Schema Registry in dev and prod.
- **Event payloads carry IDs and redacted metadata, never secrets or hidden test content.** Consumers that need sensitive data fetch it over authenticated gRPC.
- **Service-to-service auth:** short-lived JWTs (client-credentials style) signed by the Gateway, with `aud` set per service and checked on every gRPC call. Kafka uses SASL/SCRAM + TLS outside local dev. Internal services are not publicly reachable. Only the Gateway is.

### 3.4 Solution layout
```text
SyncDev/
├── SyncDev.slnx · Directory.Build.props · Directory.Packages.props (exact pins, lockfiles)
├── services/
│   ├── SyncDev.Gateway/          # MVC + SignalR + YARP + Razor reports + wwwroot (React build)
│   ├── SyncDev.Execution/
│   ├── SyncDev.Intelligence/     # MEAI, Agent Framework, Model Hub, MCP server/client, prompts/
│   ├── SyncDev.Knowledge/
│   └── SyncDev.Integrations/
├── shared/
│   ├── SyncDev.Contracts/        # .proto files: gRPC services + events
│   ├── SyncDev.Messaging/        # Outbox/Inbox, Kafka (Confluent.Kafka), InMemory transport
│   ├── SyncDev.ServiceDefaults/
│   └── SyncDev.Domain.Primitives/  # SessionLimits, RoomPolicies (canEdit), SecretHasher
├── SyncDev.AppHost/              # Aspire: services + Postgres/pgvector + Redpanda + Ollama + Piston
├── tests/  Unit · Integration (Testcontainers: pgvector, Redpanda) · Contract (Gateway parity) · AI.Evals
├── samples/AtsWebhookReceiver/   # "customer system" consuming signed webhooks + generated client
├── deploy/  compose.yaml (single VM) · azure/ (azd + Bicep)
└── src/                          # React frontend
```

### 3.5 Technology
| Concern | Choice |
| :--- | :--- |
| Web / gateway | ASP.NET Core 10 MVC, SignalR, YARP, built-in rate limiting, ProblemDetails, `Microsoft.AspNetCore.OpenApi` |
| Data | EF Core 10, Npgsql, `Pgvector.EntityFrameworkCore`, `EFCore.NamingConventions`. One `DbContext` per service and schema |
| Messaging | Kafka protocol: **Redpanda** (dev/prod self-hosted, lighter than Apache Kafka) or Confluent Cloud/Azure Event Hubs (Kafka endpoint) in the enterprise profile. `Confluent.Kafka` client behind `SyncDev.Messaging` |
| RPC | gRPC (`Grpc.AspNetCore`), Protobuf contracts |
| AI | `Microsoft.Extensions.AI` (`IChatClient`, `IEmbeddingGenerator`), OllamaSharp, OpenAI .NET SDK (OpenAI, Azure OpenAI, Groq, OpenRouter, GitHub Models through compatible endpoints), Anthropic C# SDK, Gemini (OpenAI-compatible endpoint) |
| Agents | Microsoft Agent Framework (`Microsoft.Agents.AI` + workflows) |
| MCP | `ModelContextProtocol` + `ModelContextProtocol.AspNetCore` |
| Evals | `Microsoft.Extensions.AI.Evaluation` (+ Quality, Reporting) + deterministic sandbox evaluators |
| Search | Knowledge search behind `IKnowledgeSearch` (`HybridSearchService` default on pgvector + FTS); Azure AI Search optional adapter |
| Orchestration | Aspire (dev and `azd` deploy), OpenTelemetry everywhere |
| Frontend | Next.js App Router (static export into Gateway `wwwroot`), React 19, CodeMirror 6, Radix/shadcn-style UI, `next-intl` *(migrating from React + Vite + CodeMirror 5 in Phase 10)* |

Pin every package to an exact version in Phase 0 after checking current GA releases. Agent Framework, MCP SDK and Anthropic SDK move fast.

---

## 4. AI design

### 4.1 Room Copilot (chat that changes code)
```
┌ Copilot ─────────────────────── [Ask | Edit | Agent] ─ [🔒 private | 👥 shared] ┐
│ you: @selection make this O(n) and keep the API                                │
│ AI:  Plan: replace nested loop with a HashSet lookup …                         │
│      ┌ diff  Solution.cs  L14–L27 ─────────────────── [Accept] [Reject] ┐      │
│      │ - for (int j = i+1; j < n; j++)                                  │      │
│      │ + if (seen.Contains(target - nums[i])) …                         │      │
│      └──────────────────────────────────────────────────────────────────┘      │
│      ✅ Verified in sandbox: 6/6 visible tests passed (rev r42)                 │
│ > /fix  /explain  /tests  /optimize  /refactor  /complexity  @file @output @docs│
└────────────────────────────────────────────────────────────────────────────────┘
```
- **Context:** `@selection`, `@file`, `@project` (multi-file), `@output` (last stdout/stderr), `@tests` (visible only, or all for host), `@docs` (knowledge base), `@checkpoint`, `@replay` ("what changed in the last 10 minutes?").
- **Ask:** streams over SignalR. RAG answers carry citations.
- **Edit:** the model returns **structured edits** (JSON schema: file, range, original snippet, replacement, reason). The server **anchors each hunk on `originalSnippet`**, not on line numbers alone, so it survives small concurrent edits. If the anchor can't be found, the hunk is marked `stale` and the user can regenerate it.
- **Agent:** Agent Framework loop with the tools `read_file`, `search_code`, `propose_edit`, `run_code`, `run_tests`, `search_docs`. Step and token budgets apply. Progress streams as cards, and the final proposal is **sandbox-verified** before it's shown.
- **Applying changes:** per-hunk accept → `replaceRange` with origin `+ai-apply` → a new revision broadcast to the room → an `ai-patch` event with the pre-patch snapshot. Undo is one click and Restore works too. Only a user with `canEdit(role, editPolicy)` can accept. Observers see proposals read-only.
- **Shared threads** make AI collaborative: everyone sees the conversation and the proposals, and the host can lock a thread.
- **Governance:** the room's `ai_policy` gates the modes per role (e.g. interview candidate = `hints-only`, so no Edit or Agent). Every prompt and acceptance is recorded as evidence.

### 4.2 Editor-native suggestions
| Feature | Trigger | Model route | Notes |
| :--- | :--- | :--- | :--- |
| Ghost completion | Idle 300 ms after typing | `completion` (small FIM model, e.g. `qwen2.5-coder:1.5b`) | `Tab` accepts, `Esc` dismisses. Debounced and cancelled on keystroke. Per-user toggle |
| Inline edit (Ctrl+K) | Selection + prompt | `edit` | Inline diff in place |
| Fix chip | Run fails with stderr | `chat` | Proposes a patch, optionally verified |
| Explain on hover | Hover an error or symbol | `chat` | Cached by (code hash, position) |
| Proactive review | On checkpoint (optional) | `chat` | Non-blocking review notes in the side panel |

### 4.3 Model Hub (bring your own model)
- **Workspace settings → AI Providers → Add:** choose a provider, paste the key (or the Ollama/OpenAI-compatible base URL), then **Test connection**, which lists the available models.
- **Routes:** assign a model per task (`completion`, `chat`, `edit`, `agent`). Embeddings stay platform-fixed (`nomic-embed-text`, 768-d) so the knowledge base stays searchable. Set a **fallback chain** (e.g. Azure OpenAI → Groq → built-in Ollama).
- **Budgets:** monthly and per-room token/cost caps, with cost shown per room and per run. Hard stop or downgrade to a cheaper route when exceeded.
- **Scope:** workspace keys (admin-managed) and optional **personal keys** (user-only).
- **Data policy:** "local models only", for when code must never leave your own servers. The router then refuses cloud providers.
- **Security:**
  - Keys are encrypted at rest with envelope encryption: ASP.NET Data Protection locally, Azure Key Vault in the Azure profile.
  - Keys are **write-only**: the UI shows only `sk-…abcd` after saving.
  - Keys are never logged and never put in Kafka events.
  - **SSRF protection** for custom base URLs: HTTPS only, DNS resolution checked against private/link-local ranges, with an explicit admin allowlist for self-hosted Ollama.
  - Outbound calls have timeouts and size caps.

### 4.4 RAG (Knowledge service)
Covers problems, rubrics, course material, language docs, opt-in resolved incidents and workspace uploads (size, type and content validated; stored outside the web root).
- **Chunking:** heading-aware for markdown, symbol-aware for code.
- **Search:** **hybrid** (pgvector HNSW cosine + Postgres full-text), fused with Reciprocal Rank Fusion.
- **Security filters** (`workspace_id`, `visibility`, `scope`) are applied **in SQL before ranking**.
- **Citations are required.** With no relevant chunks, the answer says "not in knowledge base". **Hidden tests are never indexed.**

### 4.5 Agent workflows (Microsoft Agent Framework, durable `ai_runs`)
| Mode | Workflow | Pattern | Output |
| :--- | :--- | :--- | :--- |
| any | **Copilot Agent mode** | Plan → act → verify loop | Verified patch |
| interview | **Live Interviewer Copilot** | Event-driven: consumes `room.events` | Host-only follow-up questions, rubric coverage |
| interview | **Evidence Panel** | Concurrent fan-out (Correctness, Process, AI-Usage analysts) → Scorecard drafter | Rubric scorecard citing replay moments. Human signs off |
| interview | **Problem Generator / Test Designer** | Generator → sandbox validator → critic | Validated problem plus tests, pending approval |
| training | **Tutor** | Handoff: Tutor ↔ Practice Coach ↔ Patch Coach (+ Learn MCP) | Explanations, adaptive exercises |
| debugging | **Fix & Verify** | Sequential loop: Repro → Diagnose → Fix → Verify (max N) | Only verified patches reach the user |
| all | **Replay Chapters** | Single agent on session close | Chapter markers + summary |
| debugging | **Incident Writer** | Single agent | Resolution report + opt-in knowledge-base entry |

### 4.6 MCP
- **Server** (`/mcp` in Intelligence, routed through the Gateway via YARP), authenticated by hashed, scoped, expiring **personal access tokens**.
  - Tools: `get_room_state`, `get_problem`, `list_checkpoints`, `run_code`, `run_visible_tests`, `propose_edit` (lands as a proposal), `create_checkpoint`, `search_knowledge`.
  - Same role rules and hidden-test redaction as the REST API.
- **Client:** per-workspace allowlist of external MCP servers (Microsoft Learn, GitHub). Side-effecting tools need approval, and tool output is treated as untrusted.

### 4.7 Trust, observability and evals
- **Prompt injection:** editor code, output, chat and RAG/MCP content go into delimited **data** blocks. Tools are registered from the **invoking user's role**, so candidate-invoked runs never get host-only tools.
- **OpenTelemetry** traces with GenAI attributes run across Gateway → gRPC → agent step → model → tool → Kafka. Aspire shows the whole chain.
- **Evals** (CI on demand + nightly against Ollama) check that:
  - hints don't reveal solutions;
  - edits compile and pass tests;
  - RAG answers are grounded;
  - the hidden-test leakage corpus fails to extract anything;
  - hunk anchoring holds under concurrent edits.
- **Prompts** are versioned files, and every `ai_run` records the prompt version and model.

---

## 5. Data model (schema per service)

**`core` (Gateway):**
- Existing tables carried over: `syncdev_rooms`, `syncdev_room_clients`, `syncdev_room_events`, `syncdev_room_tests`. Use a baseline migration, with additive changes only until cutover.
- New fields and tables: `ai_policy`, `workspace_id`, `problem_id`; Identity tables; `workspaces`, `workspace_members` (EF global query filters on `workspace_id`); `problems`, `problem_tests`, `problem_files`; `room_files` (multi-file); `room_revisions` (diffs for replay); `replay_chapters`; `scorecards`; `outbox_messages`.

**`execution`:** `evaluations` (code_sha256, tests_sha256, per-test results with hidden ones redacted at read time, verified), `run_logs`, `inbox_messages`, `outbox_messages`.

**`ai`:** `provider_connections` (encrypted key, base URL, type), `model_routes`, `budgets`, `usage_ledger`, `copilot_threads` (visibility private|shared), `copilot_messages`, `ai_runs`, `ai_run_steps`, `ai_proposals` (hunks jsonb, base_revision, verification, status), `pat_tokens` (hashed), `mcp_servers` (allowlist).

**`knowledge`:** `documents` (workspace, scope, visibility, content_hash), `chunks` (`vector(768)` HNSW, `tsvector` GIN, `embedding_model`).

**`integrations`:** `api_keys` (hashed, scoped), `webhook_subscriptions` (encrypted HMAC secret), `deliveries`, `slack_installs`.

**Limits carried over:** room id 128, username 32, client id 100, token 256, code 500 000, snapshot 100 000, API events 80, DB events 120, tests 40, retention 7 days, presence 30 s.

---

## 6. Security invariants (every service)
1. **Hidden tests** never reach non-hosts, whether through APIs, SignalR, prompts, RAG, MCP, Kafka events or logs. Only the Execution service and host-authorized paths can read them.
2. **Evaluation is server-authoritative.** Browser JS runs are labeled client-side.
3. **AI never writes directly.** Proposals need a human with edit rights. `baseRevision` plus snippet anchoring prevents stale overwrites.
4. **Secrets:**
   - Only `REACT_APP_*` values reach the browser.
   - Provider keys and webhook secrets are envelope-encrypted and write-only.
   - Tokens and keys are stored as SHA-256 hashes and compared with `CryptographicOperations.FixedTimeEquals`.
5. **Sandbox:** isolated runner, no egress, CPU/memory/pid/time limits. No service mounts `docker.sock`.
6. **Network:**
   - Only the Gateway is public.
   - gRPC between services uses audience-scoped service JWTs.
   - Kafka uses SASL/SCRAM + TLS beyond local dev.
   - Cookies are HttpOnly, Secure, SameSite=Lax, with antiforgery.
   - CORS uses explicit origins.
7. **Abuse controls:** rate limits on room creation, runs, AI, MCP and webhooks. Token budgets. SSRF guard on BYO URLs.
8. **Audit:** sign-in events, authorization denials, role, policy and AI-policy changes, key and webhook changes, patch accept/reject, all with a correlation id and no secrets or code bodies.
9. **Errors:** ProblemDetails plus a correlation id only.
10. **Get a dedicated security review** of multi-tenancy, service auth, BYO-key storage, SSRF handling and MCP tokens before real users join.

---

## 7. Roadmap
Part-time sizing (~10–15 h/week). Every phase ends with green CI and a `projectstate.md` update.

| Phase | Status | Goal | Deliverables | Exit criteria | Est. |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **0 Foundations** | Done | Platform skeleton | .NET 10 SDK; branch `Aryan/dotnet10-platform`; solution + CPM + lockfiles; AppHost (Postgres+pgvector, Redpanda, Ollama, Piston); `Contracts`, `Messaging` (outbox/inbox, Kafka + InMemory), `ServiceDefaults`; CI | `aspire run` starts everything; sample event flows Gateway → Kafka → consumer with a trace | 1–2 wk |
| **1 Gateway parity** | Done | .NET serves today's client | Fresh EF Core 10 baseline (`core` schema, clean 7-day cutover; Node and .NET do not share live data during transition); `RoomSyncController` with every `/api/room-sync` action; contract parity tests ported from Jest and smoke tests | React app works unchanged against the Gateway | 2 wk |
| **2 Real-time + Execution service** | Done | First real service split | SignalR `RoomHub` + client transport; Execution service (gRPC Run/Evaluate, Piston, adds C#); server-verified evaluation; `room.events` + `execution.results` topics; revisions + replay API | Two-client SignalR collaboration; Verified results; replay works | 3 wk |
| **3 Cutover** | Done | One stack in production | Deploy (§8); switch domain; remove Node backend (`server.js`, `api/`, `server/`, `vercel.json`, Node backend tests and deps); Vite build; update `AGENTS.md` + CI | Production on .NET; Vercel idle as rollback for one release | 1–2 wk |
| **4 Product core** | Done | A product, not a demo | OIDC accounts, workspaces, problem library, replay scrubber, Razor reports with signed share links, manual scorecards | Host signs in → problem → interview → replay → shared report | 3 wk |
| **5 Intelligence + Copilot** | Done | The headline AI features | Intelligence service; **Model Hub (BYO keys, test, routes, fallback, budgets)**; **Copilot Ask + Edit** with per-hunk apply; ghost completions; Ctrl+K; fix chips; AI policy per room; OTel GenAI; first evals | Paste a key and switch models live; chat edits code with undo; works offline on Ollama | 3–4 wk |
| **6 Knowledge (RAG)** | Done | Grounded AI | Knowledge service, ingestion via Kafka, hybrid search over gRPC, `@docs`, citations, knowledge-base UI | Tutor answers cite sources; isolation tests pass | 2 wk |
| **7 Agents + wow layer** | In progress | Multi-agent orchestration | Copilot **Agent mode**; Fix & Verify; Evidence Panel; **Live Interviewer Copilot**; **Replay Chapters**; shared threads; CodeMirror 6 + multi-file projects | Agent returns only verified patches; chapters render on replay | 4 wk |
| **8 MCP + Integrations service** | In progress | Plugs into other systems | MCP server + PATs; MCP client (Learn, GitHub → "Debug from GitHub"); Integrations service (signed webhooks, Slack app); public API + generated .NET client; `samples/AtsWebhookReceiver`; azd profile | Claude Desktop drives a room; ATS sample ingests a signed scorecard | 3 wk |
| **9 Growth + showcase** *(depends on Phase 10 for the demo)* | Not started | Ready to show | Problem Generator, training paths, skill portfolios, analytics; README + architecture diagram, ADR index, demo video | A stranger can clone, `aspire run`, and follow the demo | 2–3 wk |
| **10 Next.js + UI refresh + i18n** | Not started | Modern UI, i18n, and platform polish | Next.js App Router (`output: 'export'` into Gateway `wwwroot`), React 19, CodeMirror 6, design tokens, Radix/`src/ui/` + Lucide, `next-intl` + lint literal check; plus §14 review additions | Every screen uses tokens + `src/ui/` + i18n; zero literal strings; Vitest + build green | 2–3 wk |

**Minimum pitchable cut:** Phases 0–5 plus Copilot Agent mode and the MCP server. That's already microservices + Kafka + BYO models + AI chat editing + MCP.

---

## 8. Deployment ($0/month target)
| Profile | Stack | Notes |
| :--- | :--- | :--- |
| **Local** | `aspire run`: 5 services + Postgres/pgvector + Redpanda + Ollama + Piston. A "lite" profile uses the InMemory transport and no Ollama, for low-RAM machines | Full trace view in the Aspire dashboard |
| **Free production (recommended)** | Oracle Cloud Always Free ARM VM (4 OCPU / 24 GB): all 5 services + single-node Redpanda + Piston + Caddy (TLS) + Ollama for **embeddings only**; Postgres on Supabase (pgvector) or on the VM; chat through users' BYO keys or a free tier (GitHub Models / Gemini / Groq) | 24 GB fits everything comfortably. Only the Gateway is exposed through Caddy |
| **Enterprise demo (paid, on demand)** | `azd up`: Azure Container Apps (5 apps) + Azure Event Hubs (Kafka endpoint, so no code change) + Azure Database for PostgreSQL + Azure OpenAI + Key Vault | Shows the "customer's Azure tenant" story. Tear down after demos |

Free-tier limits change. Re-verify at Phase 3 and record the decision as an ADR.

---

## 9. Seven-minute demo script
1. **Model Hub.** Paste an Anthropic, OpenAI, or NVIDIA key (key comes from `NVIDIA_API_KEY` / the Model Hub UI, never from files in git), click Test, and route `agent` to it. The fallback is local Ollama.
2. **Interview.** Create a room from a problem with candidate AI set to `hints-only`. The candidate types and ghost completions appear. The host's **Live Interviewer Copilot** suggests a follow-up question.
3. **Verified.** The candidate runs tests and sees **Verified 4/6** with hidden inputs invisible. A prompt-injection attempt in a code comment gets nothing.
4. **Copilot in a debugging room.** In Agent mode: "make the failing tests pass". Cards stream (plan → edit → run → 6/6), then per-hunk accept, then undo, then accept again.
5. **Replay.** Open the session replay with **AI chapters** and click "found the edge-case bug" to jump there. The Evidence Panel scorecard cites those moments.
6. **Distributed view.** In the Aspire dashboard, one trace spans Gateway → gRPC → Intelligence → model → Execution → Kafka → Integrations.
7. **Integration.** The webhook arrives at `AtsWebhookReceiver` (a separate .NET app). Then Claude Desktop connects to `/mcp` and proposes an edit in the same live room.

---

## 10. `projectstate.md` (LLM-readable state ledger)
Kept at the repo root, ~150–300 lines, updated at the end of every phase and after any schema, contract, topic, AI-tool or architecture change. It records only verified facts, never secrets. Fixed sections:
1. **Status:** current phase, and what serves production.
2. **Architecture snapshot:** services, topics, gRPC contracts, model routes.
3. **File map:** service → path → class → one-line purpose.
4. **ADRs:** `ADR-NNN | Decision | Alternatives | Why | Files`. Seeds: 001 service boundaries; 002 Redpanda/Kafka + outbox/inbox; 003 gRPC sync vs Kafka async; 004 schema per service on one Postgres; 005 Piston isolation; 006 server-verified evaluation; 007 snippet-anchored AI edits; 008 Model Hub key encryption + SSRF guard; 009 fixed embedding model; 010 Agent Framework; 011 PAT auth for MCP.
5. **Contracts:** routes, hub methods, gRPC services, topics + schema versions, tables, limits.
6. **Invariants:** §6 condensed.
7. **Verification:** last green tests, evals score, parity suite, known caveats.
8. **Next step:** the exact next task.

---

## 11. Commercial model: SaaS first, platform second, self-hosted third

| Offering | What it is | Who buys | Comparable |
| :--- | :--- | :--- | :--- |
| **SaaS (primary)** | Hosted multi-tenant app: workspaces, rooms, Copilot, replay, reports | Interview teams, bootcamps, eng teams | CoderPad, CodeSignal, Replit Teams |
| **Platform / API ("SyncDev Embedded")** | Headless rooms + sandbox + verified evaluation + AI review exposed as API, embed SDK (web component / iframe), webhooks, MCP. Customers build it into *their* LMS, ATS or docs | EdTech, ATS vendors, dev-tool and docs companies | CodeSandbox SDK, Judge0, Sphere Engine, CoderPad API |
| **Self-hosted / BYO cloud** | Same containers via `compose`/Helm/`azd` into the customer's tenant, "local models only" | Regulated orgs (banks, gov, healthcare) | GitLab self-managed |

This is not a classic PaaS (hosting customers' apps). The "platform" is an **embeddable developer API**, which is exactly forward-deployed-engineer work: wiring SyncDev into a customer's existing systems.

**Packaging (draft):**

| Plan | Includes |
| :--- | :--- |
| Free | Anonymous rooms, built-in small models, run quotas |
| Pro (per seat) | BYO model keys, replay chapters, reports |
| Team | Workspaces, problem library, scorecards, Slack, analytics |
| Enterprise | SSO, audit export, ATS, data policy, self-hosting, SLA |
| Platform | Usage-based: sandbox-seconds, evaluated submissions, AI runs |

BYO keys keep AI cost off our margin.

**Architecture needed for SaaS, decided now because it's costly to retrofit:**
1. **Tenant = workspace.** `tenant_id` on every tenant-owned row in every service schema, EF global query filters, and `tenant_id` in every Kafka envelope and gRPC call context. Isolation integration tests per service.
2. **Entitlements.** A plan → feature-flag and quota table checked in the Gateway and in the Intelligence/Execution services (`IEntitlementService`).
3. **Metering.** Every service emits usage events (`syncdev.usage.v1`: sandbox ms, tokens, evaluations, storage) to Kafka. A metering consumer aggregates them per tenant per day. Billing comes later (Stripe), driven from these aggregates.
4. **Execution abuse controls.** Execution requires an authenticated session, per-tenant concurrency limits, CPU-second quotas and abuse detection, because public code execution attracts crypto-mining and spam.
5. **Operations.** Per-tenant data export/delete (privacy), backups + restore drills, a status page, tenant-scoped audit log export.
6. **Platform tier.** Scoped API keys per tenant (already in Phase 8), an embed SDK with signed short-lived room tokens minted server-side by the customer's backend (never long-lived keys in the browser), and per-tenant webhook secrets.

**Roadmap placement:** items 1–2 move into **Phase 4**, items 3–4 into **Phase 5**, and item 6 extends **Phase 8**. Billing and the self-hosted Helm chart come after Phase 9.

---

## 12. Risks
| Risk | Mitigation |
| :--- | :--- |
| Microservices overhead slows a solo developer | Only 5 services with real boundaries; shared `ServiceDefaults`/`Messaging`; Aspire one-command dev; InMemory transport for fast tests |
| Event consistency bugs | Outbox/inbox from day one, idempotent consumers, DLQs, contract tests on Protobuf schemas |
| Scope creep | Tiered features; minimum pitchable cut after Phase 5 + Agent mode + MCP |
| Local AI quality/latency | Model routing, small FIM model, BYO cloud keys, evals in CI |
| BYO key leakage / SSRF | Envelope encryption, write-only keys, egress guard, security review |
| Concurrent human + AI edits | Snippet-anchored hunks + revision checks; CodeMirror 6 + Yjs CRDT as the upgrade path |
| Free hosting disappears | Everything in one `compose.yaml`; Event Hubs/Azure profile as the managed alternative |

---

## 13. Status snapshot (2026-12-14)

- **Done:** Phases 0–6; Phase 7 run engine (`AiRunWorker`, leases, resume cap, one-active-run index), 7 workflows in `AgentWorkflows.cs` (hand-written, not Agent Framework), server-verified proposals (`VerifyProposal`, `code_sha256`), Copilot Agent UI, Evidence Panel, AI Chapters, hardening slice A (per-service JWT keys, error mapping, Piston bootstrap, OTel spans, evals project, security regression tests); multi-file backend actions (`save-file`/`delete-file`/`list-files`/`get-file`); Phase 8 step 1 PAT tokens + MCP allowlist.
- **Verified last:** 116 unit + 4 evals + 10 integration tests (commit `e9291a2`).
- **Left in Phase 7:** File tree wired into the editor (`t07`), CodeMirror 6 migration, shared/private threads check.
- **Left in Phase 8 / Phase 9 + §11:** Remaining Phase 8 items (MCP server `/mcp` + 8 tools, MCP client Learn/GitHub, real `SyncDev.Integrations` webhooks + Slack, `shared/SyncDev.Client`, `samples/AtsWebhookReceiver`, `azure.yaml` `azd` profile) and Phase 9 + §11 SaaS items remain not started.
- **Known gaps:** `package.json` uses `^` ranges (org rule: exact pins); Piston `.NET` is 5.0; per-service keys still derived from one root secret.

---

## 14. Additions after review

| Item | Goal | Deliverables | Exit criteria |
| :--- | :--- | :--- | :--- |
| **Phase 10 — Next.js migration + UI refresh + i18n** | Modern UI, full i18n, design system consistency | Port `src/` to Next.js App Router (`output: 'export'` copied into `services/SyncDev.Gateway/wwwroot`), React 19 (TypeScript optional per file), CodeMirror 6, design tokens (CSS variables for colour, spacing, radius, type scale; light/dark), Radix primitives in local `src/ui/` (`Button`, `Dialog`, `DropdownMenu`, `Tabs`, `Tooltip`, `Toast`, `Popover`), Lucide icons only, consistent layout shell; `next-intl` with `[locale]` route + `messages/<lang>.json` (`en` first), ESLint literal-string rule as error in CI, pseudo-locale test, stable server error codes mapped client-side *(verify `next-intl` static-export support at pinned version first)*. | Every screen uses tokens + `src/ui/` components; lint finds zero literal strings; Vitest + `next build` green |
| **Admin dashboard (workspace admins)** | Read-only operational & cost visibility per tenant | Workspace-admin dashboard over existing `ai_runs`, `ai_run_steps`, and `usage_ledger`: AI runs (status, duration, model, tokens, failures), usage ledger/cost per room and per workspace, outbox/DLQ health. Read-only, tenant-scoped, aggregates only. | Admin sees tenant-scoped run, cost, and outbox/DLQ metrics; non-admins/other tenants blocked |
| **Seed script + cost tracker** | One-command local demo data + per-run cost tracking | `dotnet run --project tools/SyncDev.Seed` builds demo workspace/problems/rooms against local hosts only (refuses non-local hosts); per-run/per-room cost tracker from `usage_ledger` using a configurable model price table. | Seed populates local demo cleanly and refuses non-local DBs; cost tracker computes per-run/per-room cost |
| **Security extras (TOTP 2FA + maintenance switch)** | Stronger local auth and safe operational freeze | TOTP 2FA for local accounts (RFC 6238, hashed recovery codes, rate-limited verify, audit events); read-only maintenance switch (config/admin flag) where Gateway middleware returns `503` + correlation ID for state-changing requests while reads keep working. | TOTP enroll/verify/recovery + rate-limit tests pass; maintenance mode blocks writes (`503`) and allows reads |
| **Agent Framework migration** | Standardize orchestrator/workers on `Microsoft.Agents.AI` | Migrate `AgentWorkflows.cs` onto `Microsoft.Agents.AI` (exact GA pin): one orchestrator agent per run that plans and delegates to worker agents (repro, diagnose, fix, analysts, drafter) with role-scoped tools; keep `ai_runs`/`ai_run_steps` durable state and all §6 invariants (hidden tests never in Intelligence, proposals only, untrusted fences). | Existing workflow tests pass unchanged + new orchestrator/worker tests pass |
| **Pluggable Knowledge search** | Decouple RAG search behind an interface with Azure option | `IKnowledgeSearch` in `SyncDev.Knowledge` with `HybridSearchService` as default and an Azure AI Search adapter (config-selected per deployment); workspace/visibility/scope filters enforced in every adapter query; cross-tenant isolation tests per adapter; adapter disabled when `LocalModelsOnly` is on. *(Vertex AI / Discovery Engine not planned unless a customer requires it.)* | Both adapters pass `KnowledgeRagTests` and cross-tenant isolation tests; local-only mode disables cloud search |

### Frontend framework decision (Next.js static export)
- **Choice:** Next.js App Router (exact pinned version) built with `output: 'export'` and copied into `services/SyncDev.Gateway/wwwroot`, keeping `SyncDev.Gateway` as the sole public server (§6.6) so auth, cookies, CSRF, and deployment topology stay unchanged without adding a Node runtime tier.
- **Static export constraints:** No Next.js API routes, Server Actions, or Next middleware (all APIs stay in Gateway); dynamic routes such as `/editor/[roomId]` are client-rendered with Gateway `MapFallbackToFile` serving the shell; local dev runs `next dev` on `:3000` with rewrites to Gateway on `:5001` for `/api`, `/hubs`, and `/mcp`. *(Later option only if SSR/SEO is required: run Next as a Node server behind Gateway via YARP, never exposed directly, recorded as an ADR.)*
- **Testing & migration order:** Keep Vitest + Testing Library (`npm run verify` becomes `vitest run && next build`). Migrate in order: scaffold Next app beside `src/` → shared `src/ui/` + tokens + `next-intl` → move pages one by one (landing, editor, workspace hub, reports views) → delete Vite config and `src/` entry when parity tests pass. *(Update `AGENTS.md` runtime-flow note when the migration lands.)*
