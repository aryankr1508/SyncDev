using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SyncDev.Domain.Primitives;
using SyncDev.Intelligence.Data;
using SyncDev.Intelligence.Data.Entities;

namespace SyncDev.Intelligence.Services;

internal static class AgentWorkflowSupport
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static JsonElement ParseInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }
    }

    internal static string GetStr(JsonElement root, string prop, string fallback = "") =>
        root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? fallback
            : fallback;

    internal static async Task AddStepAsync(
        IntelligenceDbContext db,
        AiRunEntity run,
        int order,
        string kind,
        string summary,
        object payload,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        _ = payload;
        db.AiRunSteps.Add(new AiRunStepEntity
        {
            StepId = Guid.NewGuid(),
            AiRunId = run.AiRunId,
            StepOrder = order,
            Kind = kind,
            Summary = summary.Length > 1990 ? summary[..1990] : summary,
            CreatedAt = timeProvider.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
    }

    internal static async Task<(AiProposalEntity? Proposal, string PlanText)> CreateAnchoredProposalAsync(
        IntelligenceDbContext db,
        AiRunEntity run,
        string baseRevision,
        string language,
        string currentCode,
        string rawModelContent,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        var hunks = TryExtractHunks(rawModelContent, out var plan);
        if (hunks.Count == 0)
        {
            return (null, plan);
        }

        var proposalId = $"prop-{Guid.NewGuid():N}";
        var proposal = new AiProposalEntity
        {
            ProposalId = proposalId,
            RoomId = run.RoomId,
            ThreadId = $"run:{run.AiRunId:N}",
            BaseRevision = baseRevision,
            Language = language,
            HunksJson = JsonSerializer.Serialize(hunks, JsonOptions),
            Status = "pending_verification",
            CreatedAt = timeProvider.GetUtcNow(),
        };

        // Sanity dry-run against current code without mutating it.
        _ = SnippetAnchor.TryApplyHunks(currentCode, hunks);
        db.AiProposals.Add(proposal);
        await db.SaveChangesAsync(ct);
        return (proposal, plan);
    }

    internal static List<EditHunk> TryExtractHunks(string rawModelResponse, out string plan)
    {
        plan = "Proposed code change";
        var trimmed = (rawModelResponse ?? string.Empty).Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstBrace = trimmed.IndexOf('{', StringComparison.Ordinal);
            var lastBrace = trimmed.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                trimmed = trimmed[firstBrace..(lastBrace + 1)];
            }
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.TryGetProperty("plan", out var p) && p.ValueKind == JsonValueKind.String)
            {
                plan = p.GetString() ?? plan;
            }

            var list = new List<EditHunk>();
            if (root.TryGetProperty("hunks", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var h in arr.EnumerateArray())
                {
                    var orig = h.TryGetProperty("originalSnippet", out var o) ? o.GetString() ?? string.Empty : string.Empty;
                    var repl = h.TryGetProperty("replacementSnippet", out var r) ? r.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrEmpty(orig))
                    {
                        continue;
                    }

                    list.Add(new EditHunk(
                        h.TryGetProperty("filePath", out var fp) ? fp.GetString() ?? "main" : "main",
                        h.TryGetProperty("startLine", out var sl) ? sl.GetInt32() : 1,
                        h.TryGetProperty("endLine", out var el) ? el.GetInt32() : 1,
                        orig,
                        repl,
                        h.TryGetProperty("reason", out var rs) ? rs.GetString() ?? string.Empty : string.Empty));
                }
            }

            return list;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static void AccumulateUsage(AiRunEntity run, ModelCompletionResult result, string promptVersion)
    {
        run.ModelUsed = $"{result.ProviderType}/{result.ModelUsed}";
        run.PromptVersion = promptVersion;
        run.PromptTokens += result.PromptTokens;
        run.CompletionTokens += result.CompletionTokens;
    }
}

public sealed class CopilotAgentWorkflow : IAiRunWorkflow
{
    private readonly IntelligenceDbContext _db;
    private readonly ModelRouterService _router;
    private readonly TimeProvider _timeProvider;

    public CopilotAgentWorkflow(IntelligenceDbContext db, ModelRouterService router, TimeProvider timeProvider)
    {
        _db = db;
        _router = router;
        _timeProvider = timeProvider;
    }

    public string Name => "copilot-agent";

    public async Task ExecuteAsync(AiRunEntity run, CancellationToken cancellationToken)
    {
        var input = AgentWorkflowSupport.ParseInput(run.InputJson);
        var prompt = AgentWorkflowSupport.GetStr(input, "prompt", "Improve or fix the code.");
        var language = AgentWorkflowSupport.GetStr(input, "language", "javascript");
        var code = AgentWorkflowSupport.GetStr(input, "code");
        var stderr = AgentWorkflowSupport.GetStr(input, "stderr");
        var baseRevision = AgentWorkflowSupport.GetStr(input, "revision");

        var planPrompt = PromptCatalog.Load("copilot-ask.v1");
        var planUser = PromptCatalog.BuildUserPrompt(
            $"Create a concise 2-3 step plan to accomplish: {prompt}",
            language,
            code,
            null,
            stderr);

        var (planRes, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId,
            run.RoomId,
            "chat",
            "agent-plan",
            run.CallerRole,
            planPrompt.Version,
            planPrompt.SystemPrompt,
            planUser,
            cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, planRes, planPrompt.Version);
        await AgentWorkflowSupport.AddStepAsync(
            _db,
            run,
            1,
            "plan",
            planRes.Content,
            new { plan = planRes.Content },
            _timeProvider,
            cancellationToken);

        var editPrompt = PromptCatalog.Load("copilot-edit.v1");
        var editUser = PromptCatalog.BuildUserPrompt(
            $"Execute this plan and return JSON {{ plan, hunks }}:\nPlan: {planRes.Content}\nGoal: {prompt}",
            language,
            code,
            null,
            stderr);

        var (editRes, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId,
            run.RoomId,
            "edit",
            "agent-propose",
            run.CallerRole,
            editPrompt.Version,
            editPrompt.SystemPrompt,
            editUser,
            cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, editRes, editPrompt.Version);

        var (proposal, planSummary) = await AgentWorkflowSupport.CreateAnchoredProposalAsync(
            _db,
            run,
            baseRevision,
            language,
            code,
            editRes.Content,
            _timeProvider,
            cancellationToken);

        run.PropertiesJson = JsonSerializer.Serialize(new
        {
            proposalId = proposal?.ProposalId ?? string.Empty,
            plan = planRes.Content,
            proposalPlan = planSummary,
            requiresVerification = proposal is not null,
        }, AgentWorkflowSupport.JsonOptions);

        await AgentWorkflowSupport.AddStepAsync(
            _db,
            run,
            2,
            "propose",
            proposal is not null
                ? $"Prepared patch '{proposal.ProposalId}' for sandbox verification: {planSummary}"
                : "No valid code edit hunk could be anchored.",
            new { proposalId = proposal?.ProposalId, planSummary },
            _timeProvider,
            cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class FixVerifyWorkflow : IAiRunWorkflow
{
    private readonly IntelligenceDbContext _db;
    private readonly ModelRouterService _router;
    private readonly TimeProvider _timeProvider;

    public FixVerifyWorkflow(IntelligenceDbContext db, ModelRouterService router, TimeProvider timeProvider)
    {
        _db = db;
        _router = router;
        _timeProvider = timeProvider;
    }

    public string Name => "fix-verify";

    public async Task ExecuteAsync(AiRunEntity run, CancellationToken cancellationToken)
    {
        var input = AgentWorkflowSupport.ParseInput(run.InputJson);
        var prompt = AgentWorkflowSupport.GetStr(input, "prompt", "Fix failing tests.");
        var language = AgentWorkflowSupport.GetStr(input, "language", "javascript");
        var code = AgentWorkflowSupport.GetStr(input, "code");
        var stderr = AgentWorkflowSupport.GetStr(input, "stderr");
        var baseRevision = AgentWorkflowSupport.GetStr(input, "revision");

        await AgentWorkflowSupport.AddStepAsync(
            _db,
            run,
            1,
            "repro",
            string.IsNullOrWhiteSpace(stderr) ? "Captured room snapshot for reproduction." : $"Captured failure output ({stderr.Length} chars).",
            new { baseRevision, hasStderr = !string.IsNullOrWhiteSpace(stderr) },
            _timeProvider,
            cancellationToken);

        var diagPrompt = PromptCatalog.Load("copilot-ask.v1");
        var diagUser = PromptCatalog.BuildUserPrompt(
            $"Diagnose the root cause concisely in 2 sentences: {prompt}",
            language,
            code,
            null,
            stderr);

        var (diagRes, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId,
            run.RoomId,
            "chat",
            "fix-diagnose",
            run.CallerRole,
            diagPrompt.Version,
            diagPrompt.SystemPrompt,
            diagUser,
            cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, diagRes, diagPrompt.Version);

        await AgentWorkflowSupport.AddStepAsync(
            _db,
            run,
            2,
            "diagnose",
            diagRes.Content,
            new { diagnosis = diagRes.Content },
            _timeProvider,
            cancellationToken);

        var fixPrompt = PromptCatalog.Load("copilot-edit.v1");
        var fixUser = PromptCatalog.BuildUserPrompt(
            $"Fix the root cause and return JSON {{ plan, hunks }}.\nDiagnosis: {diagRes.Content}\nTask: {prompt}",
            language,
            code,
            null,
            stderr);

        var (fixRes, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId,
            run.RoomId,
            "edit",
            "fix-propose",
            run.CallerRole,
            fixPrompt.Version,
            fixPrompt.SystemPrompt,
            fixUser,
            cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, fixRes, fixPrompt.Version);

        var (proposal, planSummary) = await AgentWorkflowSupport.CreateAnchoredProposalAsync(
            _db,
            run,
            baseRevision,
            language,
            code,
            fixRes.Content,
            _timeProvider,
            cancellationToken);

        run.PropertiesJson = JsonSerializer.Serialize(new
        {
            proposalId = proposal?.ProposalId ?? string.Empty,
            diagnosis = diagRes.Content,
            proposalPlan = planSummary,
            requiresVerification = proposal is not null,
        }, AgentWorkflowSupport.JsonOptions);

        await AgentWorkflowSupport.AddStepAsync(
            _db,
            run,
            3,
            "fix",
            proposal is not null
                ? $"Generated fix '{proposal.ProposalId}' awaiting server verification."
                : "Could not produce a valid edit hunk.",
            new { proposalId = proposal?.ProposalId, planSummary },
            _timeProvider,
            cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class EvidencePanelWorkflow : IAiRunWorkflow
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;

    public EvidencePanelWorkflow(IServiceScopeFactory scopeFactory, TimeProvider timeProvider)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
    }

    public string Name => "evidence-panel";

    public async Task ExecuteAsync(AiRunEntity run, CancellationToken cancellationToken)
    {
        var input = AgentWorkflowSupport.ParseInput(run.InputJson);
        var language = AgentWorkflowSupport.GetStr(input, "language", "javascript");
        var code = AgentWorkflowSupport.GetStr(input, "code");
        var eventsSummary = AgentWorkflowSupport.GetStr(input, "eventsSummary", "No recorded events.");
        var verificationSummary = AgentWorkflowSupport.GetStr(input, "verificationSummary", "No verified test run recorded.");

        var analysts = new[]
        {
            (Kind: "analyst-correctness", Focus: "Correctness & edge cases", Instruction: $"Assess code correctness and test evidence ({verificationSummary}). Cite event timestamps if present."),
            (Kind: "analyst-process", Focus: "Engineering process & debugging", Instruction: $"Assess problem-solving process, checkpoints, and iteration from timeline events:\n{eventsSummary}"),
            (Kind: "analyst-ai-usage", Focus: "AI collaboration hygiene", Instruction: "Assess independence, prompt quality, and whether suggestions were critically verified rather than blindly pasted."),
        };

        // Concurrent fan-out using isolated scopes so EF Core DbContext is never shared across parallel tasks.
        var results = await Task.WhenAll(analysts.Select(async a =>
        {
            using var scope = _scopeFactory.CreateScope();
            var router = scope.ServiceProvider.GetRequiredService<ModelRouterService>();
            var promptDef = PromptCatalog.Load("copilot-ask.v1");
            var userPrompt = PromptCatalog.BuildUserPrompt(a.Instruction, language, code, null, eventsSummary);
            var (res, _) = await router.RouteAndCompleteAsync(
                run.WorkspaceId,
                run.RoomId,
                "chat",
                a.Kind,
                run.CallerRole,
                promptDef.Version,
                promptDef.SystemPrompt,
                userPrompt,
                cancellationToken);
            return (a.Kind, a.Focus, Result: res, promptDef.Version);
        }));

        using var writeScope = _scopeFactory.CreateScope();
        var db = writeScope.ServiceProvider.GetRequiredService<IntelligenceDbContext>();
        var trackedRun = await db.AiRuns.FirstAsync(r => r.AiRunId == run.AiRunId, cancellationToken);

        var order = 1;
        foreach (var item in results)
        {
            AgentWorkflowSupport.AccumulateUsage(trackedRun, item.Result, item.Version);
            await AgentWorkflowSupport.AddStepAsync(
                db,
                trackedRun,
                order++,
                item.Kind,
                $"{item.Focus}: {item.Result.Content}",
                new { focus = item.Focus, analysis = item.Result.Content },
                _timeProvider,
                cancellationToken);
        }

        var draftPrompt = PromptCatalog.Load("copilot-ask.v1");
        var synthRouter = writeScope.ServiceProvider.GetRequiredService<ModelRouterService>();
        var combined = string.Join("\n\n", results.Select(r => $"[{r.Focus}]\n{r.Result.Content}"));
        var synthUser = PromptCatalog.BuildUserPrompt(
            $"Synthesize an objective hiring scorecard summary from these 3 analyst reports (awaiting human sign-off):\n{combined}",
            language,
            string.Empty,
            null,
            verificationSummary);
        var (draft, _) = await synthRouter.RouteAndCompleteAsync(
            trackedRun.WorkspaceId,
            trackedRun.RoomId,
            "chat",
            "evidence-drafter",
            trackedRun.CallerRole,
            draftPrompt.Version,
            draftPrompt.SystemPrompt,
            synthUser,
            cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(trackedRun, draft, draftPrompt.Version);

        trackedRun.PropertiesJson = JsonSerializer.Serialize(new
        {
            requiresHumanSignOff = true,
            draftSummary = draft.Content,
            correctness = results[0].Result.Content,
            process = results[1].Result.Content,
            aiUsage = results[2].Result.Content,
            verificationSummary,
        }, AgentWorkflowSupport.JsonOptions);

        await AgentWorkflowSupport.AddStepAsync(
            db,
            trackedRun,
            order,
            "scorecard-draft",
            draft.Content,
            new { draftSummary = draft.Content, requiresHumanSignOff = true },
            _timeProvider,
            cancellationToken);

        // Mirror values onto caller's tracked entity if worker checks Status afterwards.
        run.ModelUsed = trackedRun.ModelUsed;
        run.PromptVersion = trackedRun.PromptVersion;
        run.PromptTokens = trackedRun.PromptTokens;
        run.CompletionTokens = trackedRun.CompletionTokens;
        run.PropertiesJson = trackedRun.PropertiesJson;
    }
}

public sealed class InterviewerCopilotWorkflow : IAiRunWorkflow
{
    private readonly IntelligenceDbContext _db;
    private readonly ModelRouterService _router;
    private readonly TimeProvider _timeProvider;

    public InterviewerCopilotWorkflow(IntelligenceDbContext db, ModelRouterService router, TimeProvider timeProvider)
    {
        _db = db;
        _router = router;
        _timeProvider = timeProvider;
    }

    public string Name => "interviewer-copilot";

    public async Task ExecuteAsync(AiRunEntity run, CancellationToken cancellationToken)
    {
        var input = AgentWorkflowSupport.ParseInput(run.InputJson);
        var language = AgentWorkflowSupport.GetStr(input, "language", "javascript");
        var code = AgentWorkflowSupport.GetStr(input, "code");
        var eventsSummary = AgentWorkflowSupport.GetStr(input, "eventsSummary");

        var promptDef = PromptCatalog.Load("copilot-ask.v1");
        var userPrompt = PromptCatalog.BuildUserPrompt(
            "Host-only Interviewer Copilot: Suggest 2 targeted follow-up questions probing complexity, edge cases, and trade-offs based on the candidate's current code.",
            language,
            code,
            null,
            eventsSummary);

        var (res, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId,
            run.RoomId,
            "chat",
            "interviewer-copilot",
            "host",
            promptDef.Version,
            promptDef.SystemPrompt,
            userPrompt,
            cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, res, promptDef.Version);

        run.PropertiesJson = JsonSerializer.Serialize(new
        {
            hostOnly = true,
            guidance = res.Content,
        }, AgentWorkflowSupport.JsonOptions);

        await AgentWorkflowSupport.AddStepAsync(
            _db,
            run,
            1,
            "interviewer-prompts",
            res.Content,
            new { hostOnly = true, guidance = res.Content },
            _timeProvider,
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ReplayChaptersWorkflow : IAiRunWorkflow
{
    private readonly IntelligenceDbContext _db;
    private readonly ModelRouterService _router;
    private readonly TimeProvider _timeProvider;

    public ReplayChaptersWorkflow(IntelligenceDbContext db, ModelRouterService router, TimeProvider timeProvider)
    {
        _db = db;
        _router = router;
        _timeProvider = timeProvider;
    }

    public string Name => "replay-chapters";

    public async Task ExecuteAsync(AiRunEntity run, CancellationToken cancellationToken)
    {
        var input = AgentWorkflowSupport.ParseInput(run.InputJson);
        var language = AgentWorkflowSupport.GetStr(input, "language", "javascript");
        var eventsSummary = AgentWorkflowSupport.GetStr(input, "eventsSummary", "Session started.");

        var promptDef = PromptCatalog.Load("copilot-ask.v1");
        var chapterUserPrompt = PromptCatalog.BuildUserPrompt(
            $"Group this coding session timeline into 3-5 concise replay chapter titles and summaries:\n{eventsSummary}",
            language,
            string.Empty,
            null,
            eventsSummary);

        var (res, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId,
            run.RoomId,
            "chat",
            "replay-chapters",
            run.CallerRole,
            promptDef.Version,
            promptDef.SystemPrompt,
            chapterUserPrompt,
            cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, res, promptDef.Version);

        var chapterDrafts = new List<object>();
        if (input.TryGetProperty("events", out var evArr) && evArr.ValueKind == JsonValueKind.Array)
        {
            var idx = 0;
            foreach (var ev in evArr.EnumerateArray())
            {
                if (idx % 3 == 0 || idx == evArr.GetArrayLength() - 1)
                {
                    var rev = ev.TryGetProperty("revision", out var r) ? r.GetString() ?? string.Empty : string.Empty;
                    var kind = ev.TryGetProperty("eventType", out var k) ? k.GetString() ?? "event" : "event";
                    var actor = ev.TryGetProperty("actorName", out var a) ? a.GetString() ?? string.Empty : string.Empty;
                    chapterDrafts.Add(new
                    {
                        index = idx,
                        revision = rev,
                        title = string.IsNullOrEmpty(actor) ? kind : $"{kind} ({actor})",
                    });
                }

                idx++;
            }
        }

        run.PropertiesJson = JsonSerializer.Serialize(new
        {
            summary = res.Content,
            chapters = chapterDrafts,
        }, AgentWorkflowSupport.JsonOptions);

        await AgentWorkflowSupport.AddStepAsync(
            _db,
            run,
            1,
            "chapters",
            res.Content,
            new { summary = res.Content, chapters = chapterDrafts },
            _timeProvider,
            cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class TutorWorkflow : IAiRunWorkflow
{
    private readonly IntelligenceDbContext _db;
    private readonly ModelRouterService _router;
    private readonly TimeProvider _timeProvider;

    public TutorWorkflow(IntelligenceDbContext db, ModelRouterService router, TimeProvider timeProvider)
    {
        _db = db;
        _router = router;
        _timeProvider = timeProvider;
    }

    public string Name => "tutor";

    public async Task ExecuteAsync(AiRunEntity run, CancellationToken cancellationToken)
    {
        var input = AgentWorkflowSupport.ParseInput(run.InputJson);
        var prompt = AgentWorkflowSupport.GetStr(input, "prompt", "Guide me on the next concept and practice exercise.");
        var language = AgentWorkflowSupport.GetStr(input, "language", "javascript");
        var code = AgentWorkflowSupport.GetStr(input, "code");

        var promptDef = PromptCatalog.Load("copilot-ask.v1");
        var userPrompt = PromptCatalog.BuildUserPrompt(
            $"Training Tutor handoff: Explain the core concept behind this code and propose one short follow-up practice exercise. Request: {prompt}",
            language,
            code,
            null,
            null);

        var (res, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId,
            run.RoomId,
            "chat",
            "tutor",
            run.CallerRole,
            promptDef.Version,
            promptDef.SystemPrompt,
            userPrompt,
            cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, res, promptDef.Version);

        run.PropertiesJson = JsonSerializer.Serialize(new { lesson = res.Content }, AgentWorkflowSupport.JsonOptions);
        await AgentWorkflowSupport.AddStepAsync(_db, run, 1, "tutor", res.Content, new { lesson = res.Content }, _timeProvider, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class IncidentWriterWorkflow : IAiRunWorkflow
{
    private readonly IntelligenceDbContext _db;
    private readonly ModelRouterService _router;
    private readonly TimeProvider _timeProvider;

    public IncidentWriterWorkflow(IntelligenceDbContext db, ModelRouterService router, TimeProvider timeProvider)
    {
        _db = db;
        _router = router;
        _timeProvider = timeProvider;
    }

    public string Name => "incident-writer";

    public async Task ExecuteAsync(AiRunEntity run, CancellationToken cancellationToken)
    {
        var input = AgentWorkflowSupport.ParseInput(run.InputJson);
        var language = AgentWorkflowSupport.GetStr(input, "language", "javascript");
        var code = AgentWorkflowSupport.GetStr(input, "code");
        var eventsSummary = AgentWorkflowSupport.GetStr(input, "eventsSummary");

        var promptDef = PromptCatalog.Load("copilot-ask.v1");
        var userPrompt = PromptCatalog.BuildUserPrompt(
            "Write a concise debugging postmortem / incident knowledge note (Root Cause, Fix, Prevention).",
            language,
            code,
            null,
            eventsSummary);

        var (res, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId,
            run.RoomId,
            "chat",
            "incident-writer",
            run.CallerRole,
            promptDef.Version,
            promptDef.SystemPrompt,
            userPrompt,
            cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, res, promptDef.Version);

        run.PropertiesJson = JsonSerializer.Serialize(new { incidentMarkdown = res.Content }, AgentWorkflowSupport.JsonOptions);
        await AgentWorkflowSupport.AddStepAsync(_db, run, 1, "incident-draft", res.Content, new { incidentMarkdown = res.Content }, _timeProvider, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Phase 9 Problem Generator workflow: Generator -> Validator -> Critic.
/// </summary>
public sealed class ProblemGeneratorWorkflow : IAiRunWorkflow
{
    private readonly IntelligenceDbContext _db;
    private readonly ModelRouterService _router;
    private readonly TimeProvider _timeProvider;

    public ProblemGeneratorWorkflow(IntelligenceDbContext db, ModelRouterService router, TimeProvider timeProvider)
    {
        _db = db;
        _router = router;
        _timeProvider = timeProvider;
    }

    public string Name => "problem-generator";

    public async Task ExecuteAsync(AiRunEntity run, CancellationToken cancellationToken)
    {
        var input = AgentWorkflowSupport.ParseInput(run.InputJson);
        var topic = AgentWorkflowSupport.GetStr(input, "topic", "arrays and hashing");
        var difficulty = AgentWorkflowSupport.GetStr(input, "difficulty", "medium");
        var language = AgentWorkflowSupport.GetStr(input, "language", "javascript");

        var promptDef = PromptCatalog.Load("copilot-ask.v1");

        // Step 1: Generator
        var genPrompt = PromptCatalog.BuildUserPrompt(
            $"Generate a {difficulty} coding interview problem about '{topic}' in {language}, including problem statement, starter code, and 3 sample test cases (input + expected output).",
            language,
            string.Empty,
            null,
            null);
        var (genRes, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId, run.RoomId, "chat", "problem-generator", run.CallerRole,
            promptDef.Version, promptDef.SystemPrompt, genPrompt, cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, genRes, promptDef.Version);
        await AgentWorkflowSupport.AddStepAsync(_db, run, 1, "generator", "Generated problem draft", new { draft = genRes.Content }, _timeProvider, cancellationToken);

        // Step 2: Validator
        var valPrompt = PromptCatalog.BuildUserPrompt(
            $"Validate the generated problem for unambiguous constraints, valid {language} starter signature, and deterministic test cases:\n{genRes.Content}",
            language,
            string.Empty,
            null,
            null);
        var (valRes, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId, run.RoomId, "chat", "problem-generator", run.CallerRole,
            promptDef.Version, promptDef.SystemPrompt, valPrompt, cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, valRes, promptDef.Version);
        await AgentWorkflowSupport.AddStepAsync(_db, run, 2, "validator", "Validated constraints & tests", new { validation = valRes.Content }, _timeProvider, cancellationToken);

        // Step 3: Critic
        var criticPrompt = PromptCatalog.BuildUserPrompt(
            $"Critique difficulty calibration ({difficulty}) and edge-case coverage, and produce final structured JSON summary:\n{valRes.Content}",
            language,
            string.Empty,
            null,
            null);
        var (criticRes, _) = await _router.RouteAndCompleteAsync(
            run.WorkspaceId, run.RoomId, "chat", "problem-generator", run.CallerRole,
            promptDef.Version, promptDef.SystemPrompt, criticPrompt, cancellationToken);
        AgentWorkflowSupport.AccumulateUsage(run, criticRes, promptDef.Version);

        run.PropertiesJson = JsonSerializer.Serialize(new
        {
            topic,
            difficulty,
            language,
            draft = genRes.Content,
            validation = valRes.Content,
            critique = criticRes.Content,
        }, AgentWorkflowSupport.JsonOptions);

        await AgentWorkflowSupport.AddStepAsync(_db, run, 3, "critic", "Reviewed difficulty & edge cases", new { critique = criticRes.Content }, _timeProvider, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }
}
