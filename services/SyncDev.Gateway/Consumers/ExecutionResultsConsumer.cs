using Microsoft.AspNetCore.SignalR;
using SyncDev.Contracts.Events.V1;
using SyncDev.Gateway.Hubs;
using SyncDev.Messaging;

namespace SyncDev.Gateway.Consumers;

public sealed class ExecutionResultsConsumer : IIntegrationEventConsumer
{
    private readonly IHubContext<RoomHub> _hubContext;

    public ExecutionResultsConsumer(IHubContext<RoomHub> hubContext)
    {
        _hubContext = hubContext;
    }

    public string Topic => TopicNames.ExecutionResultsV1;
    public string ConsumerGroup => "syncdev-gateway-execution";

    public async Task ConsumeAsync(EventEnvelopeV1 envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (envelope.PayloadCase != EventEnvelopeV1.PayloadOneofCase.ExecutionCompleted
            || string.IsNullOrEmpty(envelope.RoomId))
        {
            return;
        }

        var completed = envelope.ExecutionCompleted;
        await _hubContext.Clients.Group(RoomHub.GroupName(envelope.RoomId)).SendAsync(
            "execution-completed",
            new
            {
                executionId = completed.ExecutionId,
                revision = completed.Revision,
                language = completed.Language,
                status = completed.Status,
                passed = completed.PassedCount,
                total = completed.TotalCount,
                verified = completed.Verified,
                codeSha256 = completed.CodeSha256,
                testsSha256 = completed.TestsSha256,
            },
            cancellationToken);
    }
}
