using SyncDev.Intelligence.Data.Entities;

namespace SyncDev.Intelligence.Services;

public interface IAiRunWorkflow
{
    string Name { get; }
    Task ExecuteAsync(AiRunEntity run, CancellationToken cancellationToken);
}