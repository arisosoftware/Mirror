namespace mirror.Models;

public sealed class HandlerResult
{
    public bool IsSuccess { get; init; }
    public object? Output { get; init; }
    public string? Error { get; init; }
    public List<NewTask> NextTasks { get; init; } = new();

    public static HandlerResult Success(object? output = null) => new()
    {
        IsSuccess = true,
        Output = output
    };

    public static HandlerResult Fail(string error) => new()
    {
        IsSuccess = false,
        Error = error
    };
}

public sealed record NewTask(string TaskType, string NextHandler, object? Payload);

