using System.Data;
using Dapper;
using Microsoft.AspNetCore.Mvc;

namespace mirror.Controllers;

[ApiController]
[Route("api/system")]
public sealed class DashboardController : ControllerBase
{
    private readonly IDbConnection _db;

    public DashboardController(IDbConnection db)
    {
        _db = db;
    }

    [HttpGet("stats")]
    public async Task<IActionResult> GetQueueStats(CancellationToken ct)
    {
        var sql = @"
SELECT next_handler, status, COUNT(*) AS count
FROM tasks
GROUP BY next_handler, status
ORDER BY next_handler, status;";
        var rows = await _db.QueryAsync(sql);
        return Ok(rows);
    }

    [HttpGet("errors")]
    public async Task<IActionResult> GetRecentErrors(CancellationToken ct)
    {
        var sql = @"
SELECT id, task_type, next_handler, last_error, completed_at, created_at
FROM tasks
WHERE status = 'Failed'
ORDER BY completed_at DESC NULLS LAST, created_at DESC
LIMIT 50;";
        var rows = await _db.QueryAsync(sql);
        return Ok(rows);
    }

    [HttpGet("throughput")]
    public async Task<IActionResult> GetThroughput(CancellationToken ct)
    {
        var sql = @"
SELECT next_handler, COUNT(*) AS count
FROM tasks
WHERE completed_at > NOW() - INTERVAL '1 minute'
GROUP BY next_handler
ORDER BY count DESC;";
        var rows = await _db.QueryAsync(sql);
        return Ok(rows);
    }

    [HttpGet("slow")]
    public async Task<IActionResult> GetSlowRunning(CancellationToken ct)
    {
        var sql = @"
SELECT id, next_handler, (NOW() - started_at) AS duration
FROM tasks
WHERE status = 'Running' AND started_at IS NOT NULL
ORDER BY duration DESC
LIMIT 50;";
        var rows = await _db.QueryAsync(sql);
        return Ok(rows);
    }

    [HttpPost("workers/{handlerKey}/toggle")]
    public async Task<IActionResult> ToggleWorker(string handlerKey, [FromQuery] string action, CancellationToken ct)
    {
        var isPaused = action switch
        {
            "pause" => true,
            "resume" => false,
            _ => (bool?)null
        };

        if (isPaused is null) return BadRequest("action must be pause or resume");

        await _db.ExecuteAsync(@"
INSERT INTO worker_controls (handler_key, is_paused)
VALUES (@k, @p)
ON CONFLICT (handler_key) DO UPDATE SET is_paused = EXCLUDED.is_paused, updated_at = NOW();",
            new { k = handlerKey, p = isPaused.Value });

        return Ok(new { handlerKey, paused = isPaused.Value });
    }
}

