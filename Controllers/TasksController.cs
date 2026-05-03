using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using mirror.Services;

namespace mirror.Controllers;

[ApiController]
[Route("api/tasks")]
public sealed class TasksController : ControllerBase
{
    private readonly IDbConnection _db;
    private readonly TaskHasher _hasher;

    public TasksController(IDbConnection db, TaskHasher hasher)
    {
        _db = db;
        _hasher = hasher;
    }

    public sealed record EnqueueRequest(string TaskType, string NextHandler, JsonElement? Payload, int Priority = 0);

    [HttpPost("enqueue")]
    public async Task<IActionResult> Enqueue([FromBody] EnqueueRequest req, CancellationToken ct)
    {
        object? payloadObj = req.Payload.HasValue ? req.Payload.Value : null;
        var payloadHash = _hasher.HashPayload(payloadObj);

        var inserted = await _db.ExecuteAsync(@"
INSERT INTO tasks (task_type, next_handler, payload, payload_hash, status, priority)
VALUES (@TaskType, @NextHandler, @Payload::jsonb, @PayloadHash, 'Pending', @Priority)
ON CONFLICT DO NOTHING;",
            new
            {
                req.TaskType,
                req.NextHandler,
                Payload = payloadObj is null ? "null" : JsonSerializer.Serialize(payloadObj, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                PayloadHash = payloadHash,
                req.Priority
            });

        return Ok(new { inserted, req.TaskType, req.NextHandler, payloadHash });
    }
}
