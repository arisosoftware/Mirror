using System.Data;
using System.Text.Json;
using Dapper;
using mirror.Handlers;
using mirror.Models;

namespace mirror.Services;

public sealed class WorkerOrchestrator : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly IEnumerable<WorkerDefinition> _defs;
    private readonly SqlStatements _sql;
    private readonly TaskHasher _hasher;
    private readonly ILogger<WorkerOrchestrator> _logger;

    public WorkerOrchestrator(
        IServiceProvider sp,
        IEnumerable<WorkerDefinition> defs,
        SqlStatements sql,
        TaskHasher hasher,
        ILogger<WorkerOrchestrator> logger)
    {
        _sp = sp;
        _defs = defs;
        _sql = sql;
        _hasher = hasher;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tasks = new List<Task>();

        foreach (var def in _defs)
        {
            for (var i = 0; i < Math.Max(def.Concurrency, 0); i++)
            {
                tasks.Add(RunWorker(def.HandlerKey, stoppingToken));
            }
        }

        return Task.WhenAll(tasks);
    }

    private async Task RunWorker(string handlerKey, CancellationToken ct)
    {
        var workerId = $"{Environment.MachineName}:{handlerKey}:{Guid.NewGuid():N}";

        // Ensure worker_controls row exists so pause checks don't error.
        await EnsureWorkerControlRow(handlerKey, ct);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = _sp.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<IDbConnection>();

                var paused = await db.ExecuteScalarAsync<bool>(
                    "SELECT COALESCE((SELECT is_paused FROM worker_controls WHERE handler_key = @k), false)",
                    new { k = handlerKey });

                if (paused)
                {
                    await Task.Delay(2000, ct);
                    continue;
                }

                var batch = (await db.QueryAsync<TaskRecord>(
                    _sql.Dequeue,
                    new { WorkerId = workerId, HandlerKey = handlerKey, BatchSize = 10 }
                )).AsList();

                if (batch.Count == 0)
                {
                    await Task.Delay(500, ct);
                    continue;
                }

                foreach (var task in batch)
                {
                    await ProcessTask(scope, task, handlerKey, workerId, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Worker loop error for {HandlerKey}", handlerKey);
                await Task.Delay(2000, ct);
            }
        }
    }

    private async Task EnsureWorkerControlRow(string handlerKey, CancellationToken ct)
    {
        using var scope = _sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IDbConnection>();
        await db.ExecuteAsync(@"
INSERT INTO worker_controls (handler_key, is_paused)
VALUES (@k, false)
ON CONFLICT (handler_key) DO NOTHING;", new { k = handlerKey });
    }

    private async Task ProcessTask(IServiceScope scope, TaskRecord task, string handlerKey, string workerId, CancellationToken ct)
    {
        var handler = scope.ServiceProvider.GetRequiredKeyedService<ITaskHandler>(handlerKey);

        HandlerResult result;
        try
        {
            result = await handler.ExecuteAsync(task, ct);
        }
        catch (Exception ex)
        {
            result = HandlerResult.Fail(ex.ToString());
        }

        var db = scope.ServiceProvider.GetRequiredService<IDbConnection>();
        if (db.State != System.Data.ConnectionState.Open) db.Open();

        using var tx = db.BeginTransaction();

        if (result.IsSuccess)
        {
            await db.ExecuteAsync(@"
UPDATE tasks
SET status = 'Done',
    result = @Result::jsonb,
    completed_at = NOW()
WHERE id = @Id;",
                new
                {
                    Id = task.Id,
                    Result = JsonSerializer.Serialize(result.Output, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                }, tx);

            if (result.NextTasks.Count > 0)
            {
                var rows = result.NextTasks.Select(t => new
                {
                    TaskType = t.TaskType,
                    NextHandler = t.NextHandler,
                    Payload = JsonSerializer.Serialize(t.Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                    PayloadHash = _hasher.HashPayload(t.Payload)
                });

                await db.ExecuteAsync(@"
INSERT INTO tasks (task_type, next_handler, payload, payload_hash, status)
VALUES (@TaskType, @NextHandler, @Payload::jsonb, @PayloadHash, 'Pending')
ON CONFLICT DO NOTHING;", rows, tx);
            }
        }
        else
        {
            await db.ExecuteAsync(@"
UPDATE tasks
SET 
    retry_count = retry_count + 1,
    last_error = @Error,
    status = CASE 
        WHEN retry_count + 1 >= max_retries THEN 'Failed'
        ELSE 'Pending'
    END,
    next_visible_at = NOW() + (INTERVAL '1 second' * POWER(2, retry_count)),
    locked_by = NULL
WHERE id = @Id;",
                new { Id = task.Id, Error = result.Error ?? "Unknown error" }, tx);
        }

        tx.Commit();
    }
}

