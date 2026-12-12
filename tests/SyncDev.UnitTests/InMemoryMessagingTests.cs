using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SyncDev.Contracts.Events.V1;
using SyncDev.Integrations.Consumers;
using SyncDev.Messaging;
using Xunit;

namespace SyncDev.UnitTests;

public sealed class InMemoryMessagingTests
{
    [Fact]
    public async Task PublishAsyncDeliversOnceAndPreservesTraceContext()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Messaging:Transport"] = "InMemory",
            })
            .Build();

        services.AddLogging();
        services.AddSyncDevMessaging(config);
        services.AddSingleton<SmokeEventAudit>();
        services.AddScoped<IIntegrationEventConsumer, RoomEventSmokeConsumer>();

        await using var provider = services.BuildServiceProvider();
        var bus = provider.GetRequiredService<IMessageBus>();
        var audit = provider.GetRequiredService<SmokeEventAudit>();

        using var rootActivity = new Activity("unit-test-root").Start();
        var envelope = new EventEnvelopeV1
        {
            MessageId = "msg-dedup-1",
            RoomId = "room-42",
            EventType = "syncdev.room.smoke.v1",
            SchemaVersion = 1,
            CorrelationId = "corr-42",
        };

        await bus.PublishAsync(TopicNames.RoomEventsV1, envelope);
        await bus.PublishAsync(TopicNames.RoomEventsV1, envelope);

        var observed = Assert.Single(audit.Recent());
        Assert.Equal("msg-dedup-1", observed.MessageId);
        Assert.Equal("room-42", observed.RoomId);
        Assert.Equal(rootActivity.TraceId.ToString(), observed.TraceId);
    }

    [Fact]
    public async Task TransientFailureRetriesBeforeSuccessAndOnlyMarksInboxAfterSuccess()
    {
        var state = new FlakyState();
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Messaging:Transport"] = "InMemory",
                ["Messaging:MaxConsumerRetries"] = "3",
                ["Messaging:BaseRetryDelayMs"] = "1",
            })
            .Build();

        services.AddLogging();
        services.AddSyncDevMessaging(config);
        services.AddSingleton(state);
        services.AddScoped<IIntegrationEventConsumer, FlakyConsumer>();

        await using var provider = services.BuildServiceProvider();
        var bus = provider.GetRequiredService<IMessageBus>();
        var dlq = provider.GetRequiredService<InMemoryDeadLetterStore>();

        var envelope = new EventEnvelopeV1
        {
            MessageId = "msg-flaky-1",
            RoomId = "room-flaky",
            EventType = "syncdev.room.smoke.v1",
            SchemaVersion = 1,
        };

        await bus.PublishAsync(TopicNames.RoomEventsV1, envelope);
        // Second publish must be deduplicated because attempt 3 succeeded and marked inbox.
        await bus.PublishAsync(TopicNames.RoomEventsV1, envelope);

        Assert.Equal(3, state.Attempts);
        Assert.Equal(1, state.Successes);
        Assert.Empty(dlq.Snapshot());
    }

    [Fact]
    public async Task FailingConsumerRetriesThenRoutesMessageToDeadLetterStore()
    {
        var state = new FlakyState();
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Messaging:Transport"] = "InMemory",
                ["Messaging:MaxConsumerRetries"] = "3",
                ["Messaging:BaseRetryDelayMs"] = "1",
            })
            .Build();

        services.AddLogging();
        services.AddSyncDevMessaging(config);
        services.AddSingleton(state);
        services.AddScoped<IIntegrationEventConsumer, AlwaysFailConsumer>();

        await using var provider = services.BuildServiceProvider();
        var bus = provider.GetRequiredService<IMessageBus>();
        var dlq = provider.GetRequiredService<InMemoryDeadLetterStore>();

        await bus.PublishAsync(TopicNames.RoomEventsV1, new EventEnvelopeV1
        {
            MessageId = "msg-fail-1",
            RoomId = "room-err",
            EventType = "syncdev.room.smoke.v1",
            SchemaVersion = 1,
        });

        Assert.Equal(3, state.Attempts);
        var deadLetter = Assert.Single(dlq.Snapshot());
        Assert.Equal(TopicNames.DeadLetter(TopicNames.RoomEventsV1), deadLetter.Topic);
        Assert.Equal("msg-fail-1", deadLetter.Envelope.MessageId);
    }

    private sealed class FlakyState
    {
        public int Attempts { get; set; }
        public int Successes { get; set; }
    }

    private sealed class FlakyConsumer : IIntegrationEventConsumer
    {
        private readonly FlakyState _state;

        public FlakyConsumer(FlakyState state)
        {
            _state = state;
        }

        public string Topic => TopicNames.RoomEventsV1;
        public string ConsumerGroup => "flaky-group";

        public Task ConsumeAsync(EventEnvelopeV1 envelope, CancellationToken cancellationToken)
        {
            _state.Attempts += 1;
            if (_state.Attempts < 3)
            {
                throw new InvalidOperationException("Transient downstream failure");
            }

            _state.Successes += 1;
            return Task.CompletedTask;
        }
    }

    private sealed class AlwaysFailConsumer : IIntegrationEventConsumer
    {
        private readonly FlakyState _state;

        public AlwaysFailConsumer(FlakyState state)
        {
            _state = state;
        }

        public string Topic => TopicNames.RoomEventsV1;
        public string ConsumerGroup => "always-fail-group";

        public Task ConsumeAsync(EventEnvelopeV1 envelope, CancellationToken cancellationToken)
        {
            _state.Attempts += 1;
            throw new InvalidOperationException("Simulated consumer failure");
        }
    }
}
