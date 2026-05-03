using mirror.Models;

namespace mirror.Handlers;

public interface ITaskHandler
{
    Task<HandlerResult> ExecuteAsync(TaskRecord task, CancellationToken ct);
}

