using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace SyncDev.Messaging;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddSyncDevMessaging(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<MessagingOptions>(configuration.GetSection(MessagingOptions.SectionName));

        // Aspire injects Kafka connection string under ConnectionStrings:messaging when configured.
        services.PostConfigure<MessagingOptions>(options =>
        {
            var aspireConnection = configuration.GetConnectionString("messaging");
            if (!string.IsNullOrWhiteSpace(aspireConnection))
            {
                options.BootstrapServers = aspireConnection;
            }
        });

        services.TryAddSingleton<InMemoryInboxStore>();
        services.TryAddScoped<IInboxStore>(sp => sp.GetRequiredService<InMemoryInboxStore>());
        services.TryAddSingleton<InMemoryDeadLetterStore>();
        services.TryAddSingleton<InMemoryMessageBus>();
        services.TryAddSingleton<KafkaMessageBus>();

        services.TryAddSingleton<IMessageBus>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<MessagingOptions>>().Value;
            return string.Equals(opts.Transport, "InMemory", StringComparison.OrdinalIgnoreCase)
                ? sp.GetRequiredService<InMemoryMessageBus>()
                : sp.GetRequiredService<KafkaMessageBus>();
        });

        services.AddHostedService<KafkaConsumerHostedService>();

        return services;
    }
}
