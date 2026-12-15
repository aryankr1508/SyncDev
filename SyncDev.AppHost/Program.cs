var builder = DistributedApplication.CreateBuilder(args);

var profile = builder.Configuration["AppHost:Profile"] ?? "full";
var isLiteProfile = string.Equals(profile, "lite", StringComparison.OrdinalIgnoreCase);

var postgres = builder.AddPostgres("postgres")
    .WithImage("pgvector/pgvector", "pg17")
    .WithDataVolume("syncdev-pgdata");

var syncdevDb = postgres.AddDatabase("syncdev");

var execution = builder.AddDotnetProject("syncdev-execution", "../services/SyncDev.Execution/SyncDev.Execution.csproj")
    .WithReference(syncdevDb)
    .WaitFor(syncdevDb);

var intelligence = builder.AddDotnetProject("syncdev-intelligence", "../services/SyncDev.Intelligence/SyncDev.Intelligence.csproj")
    .WithReference(syncdevDb)
    .WaitFor(syncdevDb);

var knowledge = builder.AddDotnetProject("syncdev-knowledge", "../services/SyncDev.Knowledge/SyncDev.Knowledge.csproj")
    .WithReference(syncdevDb)
    .WaitFor(syncdevDb);

var integrations = builder.AddDotnetProject("syncdev-integrations", "../services/SyncDev.Integrations/SyncDev.Integrations.csproj")
    .WithReference(syncdevDb)
    .WaitFor(syncdevDb);

var gateway = builder.AddDotnetProject("syncdev-gateway", "../services/SyncDev.Gateway/SyncDev.Gateway.csproj")
    .WithExternalHttpEndpoints()
    .WithReference(syncdevDb)
    .WithReference(execution)
    .WithReference(intelligence)
    .WithReference(knowledge)
    .WithEnvironment("Services__ExecutionUrl", execution.GetEndpoint("https"))
    .WithEnvironment("Services__IntelligenceUrl", intelligence.GetEndpoint("https"))
    .WithEnvironment("Services__KnowledgeUrl", knowledge.GetEndpoint("https"))
    .WaitFor(syncdevDb)
    .WaitFor(execution)
    .WaitFor(intelligence)
    .WaitFor(knowledge);

var services = new[] { gateway, execution, intelligence, knowledge, integrations };

if (isLiteProfile)
{
    foreach (var svc in services)
    {
        svc.WithEnvironment("Messaging__Transport", "InMemory");
    }
}
else
{
    var redpanda = builder.AddContainer("redpanda", "docker.redpanda.com/redpandadata/redpanda", "v24.3.1")
        .WithArgs(
            "redpanda",
            "start",
            "--mode", "dev-container",
            "--smp", "1",
            "--memory", "512M",
            "--overprovisioned",
            "--kafka-addr", "internal://0.0.0.0:9092,external://0.0.0.0:19092",
            "--advertise-kafka-addr", "internal://redpanda:9092,external://localhost:19092",
            "--schema-registry-addr", "0.0.0.0:8081")
        .WithEndpoint(port: 19092, targetPort: 19092, name: "kafka")
        .WithEndpoint(port: 8081, targetPort: 8081, name: "schema-registry");

    var ollama = builder.AddContainer("ollama", "ollama/ollama", "0.6.8")
        .WithHttpEndpoint(port: 11434, targetPort: 11434, name: "http")
        .WithVolume("syncdev-ollama", "/root/.ollama");

    // Pinned by digest; Piston isolate/cgroups sandbox requires --privileged on its dedicated container
    // (language packages are installed during Phase 2 Execution setup).
    var piston = builder.AddContainer("piston", "ghcr.io/engineer-man/piston")
        .WithImageSHA256("2f66b7456189c4d713aa986d98eccd0b6ee16d26c7ec5f21b30e942756fd127a")
        .WithContainerRuntimeArgs("--privileged")
        // Piston's 10s compile and 3s run defaults are too short for C# compilation and up to 10s custom runs.
        .WithEnvironment("PISTON_COMPILE_TIMEOUT", "30000")
        .WithEnvironment("PISTON_COMPILE_CPU_TIME", "30000")
        .WithEnvironment("PISTON_RUN_TIMEOUT", "10000")
        .WithEnvironment("PISTON_RUN_CPU_TIME", "10000")
        .WithHttpEndpoint(port: 2000, targetPort: 2000, name: "http")
        .WithVolume("syncdev-piston", "/piston/packages");

    foreach (var svc in services)
    {
        svc.WithEnvironment("Messaging__Transport", "Kafka")
            .WithEnvironment("Messaging__BootstrapServers", "localhost:19092")
            .WithEnvironment("Services__InternalAuthKey", "syncdev-local-dev-only-service-jwt-key-32bytes!")
            .WaitFor(redpanda);
    }

    execution.WithEnvironment("Sandbox__PistonUrl", piston.GetEndpoint("http"))
        .WithEnvironment("Sandbox__AutoInstallRuntimes", "true")
        .WaitFor(piston);
    intelligence.WithEnvironment("AI__OllamaUrl", ollama.GetEndpoint("http"))
        .WithEnvironment("AI__AllowlistedLocalHosts__0", "localhost")
        .WithEnvironment("AI__AllowlistedLocalHosts__1", "ollama")
        // A fresh Ollama container has no models; Intelligence pulls these in the background so the local fallback works.
        // Set AppHost:PullLargeModels=false on low-RAM machines to use the 1.5B model for chat as well.
        .WithEnvironment("AI__OllamaAutoPullModels__0", "qwen2.5-coder:1.5b")
        // Knowledge search embeds with this model (~270 MB); without it search uses a weaker deterministic vector.
        .WithEnvironment("AI__OllamaAutoPullModels__1", "nomic-embed-text")
        .WaitFor(ollama);

    var pullLargeModels = !string.Equals(builder.Configuration["AppHost:PullLargeModels"], "false", StringComparison.OrdinalIgnoreCase);
    if (pullLargeModels)
    {
        intelligence.WithEnvironment("AI__OllamaAutoPullModels__2", "qwen2.5-coder:7b");
    }
    else
    {
        intelligence.WithEnvironment("AI__OllamaChatModel", "qwen2.5-coder:1.5b");
    }
    knowledge.WithEnvironment("AI__OllamaUrl", ollama.GetEndpoint("http"))
        .WaitFor(ollama);
}

var nvidiaApiKey = Environment.GetEnvironmentVariable("NVIDIA_API_KEY") ?? ReadEnvLocalValue("NVIDIA_API_KEY");
if (!string.IsNullOrWhiteSpace(nvidiaApiKey))
{
    intelligence
        .WithEnvironment("AI__FallbackProviderType", "openai")
        .WithEnvironment("AI__FallbackBaseUrl", "https://integrate.api.nvidia.com/v1")
        .WithEnvironment("AI__FallbackModel", "qwen/qwen4-35b-a3b")
        .WithEnvironment("AI__FallbackApiKey", nvidiaApiKey);
}

builder.Build().Run();

static string? ReadEnvLocalValue(string key)
{
    var candidates = new[]
    {
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".env.local"),
        Path.Combine(Directory.GetCurrentDirectory(), ".env.local"),
        Path.Combine(Directory.GetCurrentDirectory(), "..", ".env.local"),
    };

    foreach (var path in candidates)
    {
        if (!File.Exists(path))
        {
            continue;
        }

        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('#') || !trimmed.StartsWith($"{key}=", StringComparison.Ordinal))
            {
                continue;
            }

            var value = trimmed[(key.Length + 1)..].Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }
    }

    return null;
}
