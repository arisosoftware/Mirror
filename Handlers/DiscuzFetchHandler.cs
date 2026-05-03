using mirror.Models;

namespace mirror.Handlers;

// Placeholder handler so the worker engine can run end-to-end.
// Replace with real HTTP fetch logic later.
public sealed class DiscuzFetchHandler : ITaskHandler
{
    public Task<HandlerResult> ExecuteAsync(TaskRecord task, CancellationToken ct)
    {
        var output = new
        {
            task.Id,
            task.TaskType,
            task.NextHandler,
            fetchedAt = DateTime.UtcNow
        };

        // Example: spawn a follow-up parse task.
        var next = new NewTask(
            TaskType: "discuz:list-parse",
            NextHandler: "parser-discuz-list:v1",
            Payload: task.Payload);

        return Task.FromResult(new HandlerResult
        {
            IsSuccess = true,
            Output = output,
            NextTasks = new List<NewTask> { next }
        });
    }
}
