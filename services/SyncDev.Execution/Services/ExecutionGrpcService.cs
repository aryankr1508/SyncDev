using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using SyncDev.Contracts.Events.V1;
using SyncDev.Contracts.Execution.V1;
using SyncDev.Domain.Primitives;
using SyncDev.Execution.Data;
using SyncDev.Messaging;

namespace SyncDev.Execution.Services;

public sealed class ExecutionGrpcService : ExecutionGrpc.ExecutionGrpcBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IExecutionRunner _runner;
    private readonly ExecutionDbContext _db;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ExecutionGrpcService> _logger;

    public ExecutionGrpcService(
        IExecutionRunner runner,
        ExecutionDbContext db,
        TimeProvider timeProvider,
        ILogger<ExecutionGrpcService> logger)
    {
        _runner = runner;
        _db = db;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public override async Task<RunCodeResponse> Run(RunCodeRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateCodeRequest(request.Language, request.Source, request.TimeoutMs);

        var output = await _runner.ExecuteAsync(
            new ExecutionRunInput(request.Language, request.Source, request.Stdin ?? string.Empty, request.TimeoutMs),
            context.CancellationToken);

        var runId = Guid.NewGuid().ToString("N");
        var now = _timeProvider.GetUtcNow();
        var roomId = RoomPolicies.Normalize(request.RoomId, SessionLimits.RoomIdMaxLength);
        var revision = RoomPolicies.Normalize(request.Revision, 160);
        var language = request.Language.Trim().ToLowerInvariant();
        var codeSha = SecretHasher.Hash(request.Source);

        _db.RunLogs.Add(new RunLogEntity
        {
            RunId = runId,
            RoomId = roomId,
            Revision = revision,
            Language = language,
            Status = output.Status,
            ExitCode = output.ExitCode,
            DurationMs = output.DurationMs,
            Stdout = TruncateMetadata(output.Stdout),
            Stderr = TruncateMetadata(output.Stderr),
            Provider = output.Provider,
            CreatedAt = now,
        });

        if (!string.IsNullOrEmpty(roomId))
        {
            AddExecutionCompletedOutbox(
                runId,
                roomId,
                revision,
                language,
                output.Status,
                output.ExitCode,
                output.DurationMs,
                passedCount: 0,
                totalCount: 0,
                verified: false,
                codeSha,
                testsSha: string.Empty,
                now);
        }

        await _db.SaveChangesAsync(context.CancellationToken);
        ExecutionLog.RunCompleted(_logger, language, runId, roomId, output.Status, output.DurationMs);

        return new RunCodeResponse
        {
            Status = output.Status,
            Stdout = output.Stdout,
            Stderr = output.Stderr,
            ExitCode = output.ExitCode,
            DurationMs = output.DurationMs,
            Provider = output.Provider,
        };
    }

    public override async Task<EvaluateCodeResponse> Evaluate(EvaluateCodeRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateCodeRequest(request.Language, request.Source, request.TimeoutMs);

        if (request.TestCases.Count > SessionLimits.MaxTestsPerRoom)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"At most {SessionLimits.MaxTestsPerRoom} test cases can be evaluated."));
        }

        var language = request.Language.Trim().ToLowerInvariant();
        var evaluationId = Guid.NewGuid().ToString("N");
        var roomId = RoomPolicies.Normalize(request.RoomId, SessionLimits.RoomIdMaxLength);
        var revision = RoomPolicies.Normalize(request.Revision, 160);
        var codeSha = SecretHasher.Hash(request.Source);
        var testsSha = ComputeTestsSha256(request.TestCases);

        var response = new EvaluateCodeResponse
        {
            EvaluationId = evaluationId,
            CodeSha256 = codeSha,
            TestsSha256 = testsSha,
            Verified = true,
            TotalCount = request.TestCases.Count,
        };

        var storedResults = new List<object>(request.TestCases.Count);
        var totalDuration = 0L;
        var passedCount = 0;

        using var overallDeadlineCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        overallDeadlineCts.CancelAfter(TimeSpan.FromSeconds(30));

        for (var i = 0; i < request.TestCases.Count; i++)
        {
            if (overallDeadlineCts.IsCancellationRequested && !context.CancellationToken.IsCancellationRequested)
            {
                throw new RpcException(new Status(
                    StatusCode.DeadlineExceeded,
                    $"Suite evaluation exceeded the 30-second total execution deadline after {i} of {request.TestCases.Count} cases."));
            }

            var tc = request.TestCases[i];
            ExecutionRunOutput runOutput;
            try
            {
                runOutput = await _runner.ExecuteAsync(
                    new ExecutionRunInput(language, request.Source, tc.Stdin ?? string.Empty, request.TimeoutMs),
                    overallDeadlineCts.Token);
            }
            catch (OperationCanceledException) when (!context.CancellationToken.IsCancellationRequested)
            {
                throw new RpcException(new Status(
                    StatusCode.DeadlineExceeded,
                    $"Suite evaluation exceeded the 30-second total execution deadline after {i} of {request.TestCases.Count} cases."));
            }

            totalDuration += runOutput.DurationMs;
            var passed = string.Equals(runOutput.Status, "success", StringComparison.Ordinal)
                && string.Equals(NormalizeForComparison(runOutput.Stdout), NormalizeForComparison(tc.ExpectedOutput), StringComparison.Ordinal);

            if (passed)
            {
                passedCount += 1;
            }

            var safeLabel = tc.IsHidden ? $"Hidden test {i + 1}" : tc.Label;
            var caseResult = new EvaluationCaseResult
            {
                TestId = tc.TestId,
                Label = safeLabel,
                IsHidden = tc.IsHidden,
                Passed = passed,
                Status = runOutput.Status,
                ActualOutputRedacted = tc.IsHidden ? string.Empty : TruncateMetadata(runOutput.Stdout),
                StderrRedacted = tc.IsHidden ? string.Empty : TruncateMetadata(runOutput.Stderr),
                DurationMs = runOutput.DurationMs,
            };

            response.Results.Add(caseResult);
            storedResults.Add(new
            {
                testId = tc.TestId,
                label = safeLabel,
                hidden = tc.IsHidden,
                passed,
                status = runOutput.Status,
                durationMs = runOutput.DurationMs,
            });
        }

        response.PassedCount = passedCount;

        var now = _timeProvider.GetUtcNow();
        _db.Evaluations.Add(new EvaluationEntity
        {
            EvaluationId = evaluationId,
            RoomId = roomId,
            Revision = revision,
            Language = language,
            CodeSha256 = codeSha,
            TestsSha256 = testsSha,
            Verified = true,
            PassedCount = passedCount,
            TotalCount = request.TestCases.Count,
            ResultsJson = JsonSerializer.Serialize(storedResults, JsonOptions),
            CreatedAt = now,
        });

        if (!string.IsNullOrEmpty(roomId))
        {
            AddExecutionCompletedOutbox(
                evaluationId,
                roomId,
                revision,
                language,
                passedCount == request.TestCases.Count ? "success" : "error",
                passedCount == request.TestCases.Count ? 0 : 1,
                totalDuration,
                passedCount,
                request.TestCases.Count,
                verified: true,
                codeSha,
                testsSha,
                now);
        }

        await _db.SaveChangesAsync(context.CancellationToken);
        ExecutionLog.EvaluationCompleted(_logger, language, evaluationId, roomId, passedCount, request.TestCases.Count);

        return response;
    }

    private void ValidateCodeRequest(string language, string source, int timeoutMs)
    {
        if (!_runner.IsSupported(language))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"Language '{language}' is not supported."));
        }

        if (source is null || source.Length > SessionLimits.ExecutionSourceMaxLength)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Source code exceeds the 100 KB limit."));
        }

        if (timeoutMs != 0 && (timeoutMs < SessionLimits.ExecutionMinTimeoutMs || timeoutMs > SessionLimits.ExecutionMaxTimeoutMs))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Execution timeout is out of range."));
        }
    }

    private void AddExecutionCompletedOutbox(
        string executionId,
        string roomId,
        string revision,
        string language,
        string status,
        int exitCode,
        long durationMs,
        int passedCount,
        int totalCount,
        bool verified,
        string codeSha,
        string testsSha,
        DateTimeOffset now)
    {
        var messageId = Guid.NewGuid().ToString("N");
        var traceParent = Activity.Current?.Id ?? string.Empty;
        var correlationId = Activity.Current?.TraceId.ToString() ?? messageId;

        var envelope = new EventEnvelopeV1
        {
            MessageId = messageId,
            RoomId = roomId,
            EventType = "syncdev.execution.completed.v1",
            SchemaVersion = 1,
            CorrelationId = correlationId,
            TraceParent = traceParent,
            OccurredAtUnixMs = now.ToUnixTimeMilliseconds(),
            ExecutionCompleted = new ExecutionCompletedV1
            {
                ExecutionId = executionId,
                RoomId = roomId,
                Revision = revision,
                Language = language,
                Status = status,
                ExitCode = exitCode,
                DurationMs = durationMs,
                PassedCount = passedCount,
                TotalCount = totalCount,
                Verified = verified,
                CodeSha256 = codeSha,
                TestsSha256 = testsSha,
            },
        };

        _db.OutboxMessages.Add(new ExecutionOutboxMessageEntity
        {
            MessageId = messageId,
            Topic = TopicNames.ExecutionResultsV1,
            PartitionKey = roomId,
            Payload = envelope.ToByteArray(),
            CorrelationId = correlationId,
            TraceParent = traceParent,
            CreatedAtUtc = now,
        });
    }

    private static string ComputeTestsSha256(IEnumerable<EvaluationTestCase> testCases)
    {
        var sb = new StringBuilder();
        foreach (var tc in testCases.OrderBy(t => t.TestId, StringComparer.Ordinal))
        {
            sb.Append(tc.TestId).Append('|')
                .Append(tc.IsHidden ? '1' : '0').Append('|')
                .Append(tc.Stdin).Append('|')
                .Append(tc.ExpectedOutput).Append('\n');
        }

        return SecretHasher.Hash(sb.ToString());
    }

    private static string NormalizeForComparison(string? value) =>
        (value ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();

    private static string TruncateMetadata(string? value) =>
        string.IsNullOrEmpty(value)
            ? string.Empty
            : (value.Length <= SessionLimits.RunOutputMetadataMaxLength ? value : value[..SessionLimits.RunOutputMetadataMaxLength]);
}
