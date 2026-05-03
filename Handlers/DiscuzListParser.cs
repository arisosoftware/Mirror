using mirror.Models;

namespace mirror.Handlers;

// Placeholder handler so the worker engine can run end-to-end.
// Replace with real HTML parsing logic later.
public sealed class DiscuzListParser : ITaskHandler
{
    public Task<HandlerResult> ExecuteAsync(TaskRecord task, CancellationToken ct)
    {
        var output = new
        {
            task.Id,
            task.TaskType,
            parsedAt = DateTime.UtcNow
        };

        return Task.FromResult(HandlerResult.Success(output));
    }
}

