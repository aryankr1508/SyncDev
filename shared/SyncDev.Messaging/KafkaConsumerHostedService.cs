using System.Diagnostics;
using System.Globalization;
using System.Text;
using Confluent.Kafka;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SyncDev.Contracts.Events.V1;

namespace SyncDev.Messaging;

public sealed class KafkaConsumerHostedService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IOptions<MessagingOptions> _options;
    private readonly ILogger<KafkaConsumerHostedService> _logger;

    public KafkaConsumerHostedService(
        IServiceProvider serviceProvider,
        IOptions<MessagingOptions> options,
        ILogger<KafkaConsumerHostedService> logger)
    {
        _serviceProvider = serviceProvider;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.Equals(_options.Value.Transport, "InMemory", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        using var discoveryScope = _serviceProvider.CreateScope();
        var consumers = discoveryScope.ServiceProvider
            .GetServices<IIntegrationEventConsumer>()
            .ToArray();

        if (consumers.Length == 0)
        {
            MessagingLog.NoKafkaConsumersRegistered(_logger);
            return;
        }

        var grouped = consumers.GroupBy(c => c.ConsumerGroup, StringComparer.Ordinal).ToArray();
        var tasks = grouped.Select(group => RunConsumerGroupAsync(group.Key, group.ToArray(), stoppingToken));
        await Task.WhenAll(tasks);
    }

    private async Task RunConsumerGroupAsync(
        string consumerGroup,
        IIntegrationEventConsumer[] groupConsumers,
        CancellationToken stoppingToken)
    {
        await Task.Yield();

        var opts = _options.Value;
        var consumerConfig = new ConsumerConfig
        {
            BootstrapServers = opts.BootstrapServers,
            GroupId = consumerGroup,
            ClientId = $"{opts.ClientId}-{consumerGroup}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
            AllowAutoCreateTopics = true,
        };
        KafkaMessageBus.ApplySecurity(consumerConfig, opts);

        var dlqConfig = KafkaMessageBus.BuildProducerConfig(opts);
        using var consumer = new ConsumerBuilder<string, byte[]>(consumerConfig).Build();
        using var dlqProducer = new ProducerBuilder<string, byte[]>(dlqConfig).Build();

        var topics = groupConsumers.Select(c => c.Topic).Distinct(StringComparer.Ordinal).ToArray();
        consumer.Subscribe(topics);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            var topicList = string.Join(", ", topics);
            MessagingLog.KafkaConsumerSubscribed(_logger, consumerGroup, topicList);
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ConsumeResult<string, byte[]>? result;
                try
                {
                    result = consumer.Consume(TimeSpan.FromMilliseconds(250));
                }
                catch (ConsumeException ex)
                {
                    MessagingLog.KafkaConsumeError(_logger, ex, consumerGroup);
                    await Task.Delay(1000, stoppingToken);
                    continue;
                }

                if (result is null || result.IsPartitionEOF)
                {
                    continue;
                }

                await ProcessMessageAsync(result, consumerGroup, dlqProducer, stoppingToken);
                consumer.Commit(result);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            consumer.Close();
            dlqProducer.Flush(TimeSpan.FromSeconds(5));
        }
    }

    private async Task ProcessMessageAsync(
        ConsumeResult<string, byte[]> result,
        string consumerGroup,
        IProducer<string, byte[]> dlqProducer,
        CancellationToken stoppingToken)
    {
        EventEnvelopeV1 envelope;
        try
        {
            envelope = EventEnvelopeV1.Parser.ParseFrom(result.Message.Value);
        }
        catch (InvalidProtocolBufferException ex)
        {
            MessagingLog.InvalidProtobufPayload(_logger, ex, result.Topic);
            await SendToDlqAsync(dlqProducer, result.Topic, result.Message.Key, result.Message.Value, ex.Message, 1, stoppingToken);
            return;
        }

        ActivityContext.TryParse(envelope.TraceParent, null, out var parentContext);
        using var activity = InMemoryMessageBus.ActivitySource.StartActivity(
            $"process {result.Topic}",
            ActivityKind.Consumer,
            parentContext);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", result.Topic);
        activity?.SetTag("messaging.consumer.group.name", consumerGroup);
        activity?.SetTag("messaging.message.id", envelope.MessageId);
        activity?.SetTag("syncdev.room_id", envelope.RoomId);

        var maxAttempts = Math.Max(1, _options.Value.MaxConsumerRetries);
        var baseDelayMs = Math.Max(0, _options.Value.BaseRetryDelayMs);

        Exception? lastException = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var inbox = scope.ServiceProvider.GetRequiredService<IInboxStore>();
                var matchingConsumers = scope.ServiceProvider
                    .GetServices<IIntegrationEventConsumer>()
                    .Where(c => c.ConsumerGroup == consumerGroup && c.Topic == result.Topic)
                    .ToArray();

                var executed = await inbox.ExecuteInTransactionAsync(
                    envelope.MessageId,
                    consumerGroup,
                    async ct =>
                    {
                        foreach (var item in matchingConsumers)
                        {
                            await item.ConsumeAsync(envelope, ct);
                        }
                    },
                    stoppingToken);

                if (!executed)
                {
                    MessagingLog.SkippingDuplicateMessage(_logger, envelope.MessageId, consumerGroup);
                }

                lastException = null;
                break;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastException = ex;
                if (attempt < maxAttempts)
                {
                    var jitterMs = Random.Shared.Next(0, 50);
                    var delayMs = (baseDelayMs * (1 << (attempt - 1))) + jitterMs;
                    MessagingLog.ConsumerRetrying(
                        _logger,
                        ex,
                        consumerGroup,
                        attempt,
                        maxAttempts,
                        envelope.MessageId,
                        delayMs);

                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs, stoppingToken);
                    }
                }
            }
        }

        if (lastException is not null)
        {
            activity?.SetStatus(ActivityStatusCode.Error, lastException.Message);
            MessagingLog.KafkaConsumerHandlerFailed(_logger, lastException, consumerGroup, envelope.MessageId, maxAttempts);
            await SendToDlqAsync(
                dlqProducer,
                result.Topic,
                result.Message.Key,
                result.Message.Value,
                lastException.Message,
                maxAttempts,
                stoppingToken);
        }
    }

    private static async Task SendToDlqAsync(
        IProducer<string, byte[]> dlqProducer,
        string sourceTopic,
        string key,
        byte[] payload,
        string error,
        int attempts,
        CancellationToken stoppingToken)
    {
        var headers = new Headers
        {
            { "dlq-source-topic", Encoding.UTF8.GetBytes(sourceTopic) },
            { "dlq-error", Encoding.UTF8.GetBytes(error) },
            { "dlq-attempts", Encoding.UTF8.GetBytes(attempts.ToString(CultureInfo.InvariantCulture)) },
        };

        await dlqProducer.ProduceAsync(
            TopicNames.DeadLetter(sourceTopic),
            new Message<string, byte[]> { Key = key, Value = payload, Headers = headers },
            stoppingToken);
    }
}
