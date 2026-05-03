using System.Text.Json;

namespace mirror.Models;

public sealed class TaskRecord
{
    public long Id { get; init; }
    public string TaskType { get; init; } = "";
    public string NextHandler { get; init; } = "";

    public JsonDocument? Payload { get; init; }
    public JsonDocument? Result { get; init; }

    public string Status { get; init; } = "";
    public int RetryCount { get; init; }
    public int MaxRetries { get; init; }

    public DateTime NextVisibleAt { get; init; }

    public string? LockedBy { get; init; }
    public DateTime? LockedAt { get; init; }

    public DateTime CreatedAt { get; init; }
    public DateTime? StartedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public string? LastError { get; init; }

    public string? PayloadHash { get; init; }
    public int Priority { get; init; }
}
