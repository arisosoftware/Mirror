 

This is where the rubber meets the road. As a senior engineer, you know that transitioning from a conceptual data model to a concrete .NET implementation requires strict boundaries between your concurrency logic, your routing, and your actual business rules (the parsing/fetching).

Using ASP.NET Core 8 gives us access to some fantastic modern features, specifically **Keyed Dependency Injection**, which is tailor-made for our `next_handler` routing strategy.

Here is the complete Requirement Document followed by the architectural implementation design.

---

### Part 1: Product Requirements Document (PRD)

**Project:** Distributed Workflow & Crawler Engine
**Environment:** ASP.NET Core 8 Web API + PostgreSQL + jQuery (Dev Local)
**Database Connection:** `Host=localhost;Database=mirror;Username=airsoft;Password=111111;`

#### Core Requirements (Verified)
1.  **State Machine Routing:** Tasks flow through the system based purely on the `next_handler` column, avoiding hardcoded sequential logic.
2.  **Concurrency Safety:** Multiple workers must be able to poll the database simultaneously without race conditions or duplicate processing (utilizing PostgreSQL `FOR UPDATE SKIP LOCKED`).
3.  **Transactional Integrity:** A worker marking a task as "Done" and inserting *new* sub-tasks must happen within a single atomic database transaction.
4.  **Hot/Cold Data Tiering:** Completed or permanently failed tasks must be moved to an archive table (`tasks_archive`) to maintain high performance on the active `tasks` queue.
5.  **Observability & Control (Dashboard):**
    *   Monitor queue sizes (Pending, Running, Failed, Done).
    *   View recent error logs and exceptions.
    *   Start, Stop, Pause, and Resume specific worker services dynamically at runtime.

---

### Part 2: C# Implementation Architecture

We will use a modular structure. Since this is highly concurrent and relies heavily on PostgreSQL-specific locking, **Dapper** (or raw `Npgsql`) is strongly recommended over EF Core for the queue-polling mechanism to ensure exact SQL execution and minimize allocation overhead. EF Core can still be used for the Dashboard reads if desired.

#### 1. The .NET 8 Keyed DI Registry (The Router)
Instead of a giant switch statement, we use .NET 8 Keyed Services to map `next_handler` strings directly to their implementation classes.

```csharp
// Program.cs
var builder = WebApplication.CreateBuilder(args);

// Register DB Connection
builder.Services.AddScoped<IDbConnection>(sp => 
    new NpgsqlConnection("Host=localhost;Database=mirror;Username=airsoft;Password=111111;"));

// 1. Register handlers using .NET 8 Keyed DI
builder.Services.AddKeyedScoped<ITaskHandler, DiscuzFetchHandler>("fetcher-discuz");
builder.Services.AddKeyedScoped<ITaskHandler, DiscuzListParser>("parser-discuz-list");

// 2. Register the Worker Control Singleton (for Pause/Resume)
builder.Services.AddSingleton<IWorkerControlManager, WorkerControlManager>();

// 3. Register Hosted Services (The actual background loops)
builder.Services.AddHostedService<WorkerHost<DiscuzFetchHandler>>("fetcher-discuz");
builder.Services.AddHostedService<ArchiveJanitorService>(); 
```

#### 2. The Worker Control Manager (Pause/Resume Logic)
To fulfill the dashboard requirement of pausing/resuming, we need a thread-safe state manager.

```csharp
public class WorkerControlManager : IWorkerControlManager
{
    private readonly ConcurrentDictionary<string, bool> _pausedWorkers = new();

    public void Pause(string workerName) => _pausedWorkers[workerName] = true;
    public void Resume(string workerName) => _pausedWorkers[workerName] = false;
    public bool IsPaused(string workerName) => _pausedWorkers.TryGetValue(workerName, out var paused) && paused;
    
    // Additional methods to get status for the Dashboard
}
```

#### 3. The Handler Interface & Transaction Flow
Every worker follows a strict contract. It receives the payload, does work, and returns a result which *may* contain new tasks to enqueue.

```csharp
public interface ITaskHandler
{
    // Executes the business logic (fetching HTTP, parsing HTML, etc.)
    // Returns a result object containing the modified task status and any new tasks to spawn.
    Task<HandlerResult> ExecuteAsync(TaskRecord task, CancellationToken ct);
}

public class HandlerResult
{
    public bool IsSuccess { get; set; }
    public string? ErrorMessage { get; set; }
    public JsonDocument? OutputResult { get; set; }
    public List<NewTaskDefinition> NextTasksToSpawn { get; set; } = new();
}
```

#### 4. The Core BackgroundService (The Engine)
This is the heart of the system. It runs continuously, respecting the Pause/Resume flags, and safely dequeues work using `SKIP LOCKED`.

```csharp
public class WorkerHost : BackgroundService
{
    private readonly string _handlerKey;
    private readonly IServiceProvider _serviceProvider;
    private readonly IWorkerControlManager _control;
    private readonly ILogger<WorkerHost> _logger;

    public WorkerHost(string handlerKey, IServiceProvider serviceProvider, IWorkerControlManager control)
    {
        _handlerKey = handlerKey;
        _serviceProvider = serviceProvider;
        _control = control;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var workerId = Guid.NewGuid().ToString("N"); // Unique ID for this thread

        while (!stoppingToken.IsCancellationRequested)
        {
            if (_control.IsPaused(_handlerKey))
            {
                await Task.Delay(2000, stoppingToken);
                continue;
            }

            using var scope = _serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IDbConnection>();
            db.Open();

            using var transaction = db.BeginTransaction();

            try
            {
                // 1. ATOMIC DEQUEUE: Get work and lock it immediately
                var fetchSql = @"
                    UPDATE tasks
                    SET status = 'Running', locked_by = @WorkerId, locked_at = NOW()
                    WHERE id = (
                        SELECT id FROM tasks
                        WHERE status = 'Pending' AND next_handler = @HandlerKey
                        ORDER BY priority DESC, created_at ASC
                        LIMIT 1
                        FOR UPDATE SKIP LOCKED
                    ) RETURNING *;";

                var taskRecord = await db.QuerySingleOrDefaultAsync<TaskRecord>(
                    fetchSql, new { WorkerId = workerId, HandlerKey = _handlerKey }, transaction);

                if (taskRecord == null)
                {
                    // No work available, back off to prevent CPU spin
                    transaction.Commit();
                    await Task.Delay(1000, stoppingToken);
                    continue;
                }

                // 2. RESOLVE HANDLER & EXECUTE
                var handler = scope.ServiceProvider.GetKeyedService<ITaskHandler>(_handlerKey);
                var handlerResult = await handler.ExecuteAsync(taskRecord, stoppingToken);

                // 3. APPLY RESULTS AND SPAWN NEW TASKS IN SAME TRANSACTION
                if (handlerResult.IsSuccess)
                {
                    // Mark current as done
                    await db.ExecuteAsync(
                        "UPDATE tasks SET status = 'Done', result = @Result::jsonb WHERE id = @Id",
                        new { Result = handlerResult.OutputResult?.RootElement.ToString(), Id = taskRecord.Id }, 
                        transaction);

                    // Insert child tasks
                    if (handlerResult.NextTasksToSpawn.Any())
                    {
                        var insertSql = @"
                            INSERT INTO tasks (source_url, site, task_type, next_handler, payload)
                            VALUES (@SourceUrl, @Site, @TaskType, @NextHandler, @Payload::jsonb)
                            ON CONFLICT (source_url, task_type) DO NOTHING;"; // Prevents duplicate loops
                            
                        await db.ExecuteAsync(insertSql, handlerResult.NextTasksToSpawn, transaction);
                    }
                }
                else
                {
                    // Handle failure, increment retry, or mark as Failed
                    await db.ExecuteAsync(
                        @"UPDATE tasks 
                          SET retry_count = retry_count + 1, 
                              last_error = @Error,
                              status = CASE WHEN retry_count >= max_retries THEN 'Failed' ELSE 'Pending' END,
                              locked_by = NULL
                          WHERE id = @Id",
                        new { Error = handlerResult.ErrorMessage, Id = taskRecord.Id }, 
                        transaction);
                }

                transaction.Commit();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Fatal error in worker loop for {Handler}", _handlerKey);
                transaction.Rollback();
                await Task.Delay(5000, stoppingToken); // Circuit breaker delay
            }
        }
    }
}
```

---

### Part 3: The Dashboard API & Frontend (jQuery)

We expose simple endpoints for the UI to consume.

#### Web API Controllers
```csharp
[ApiController]
[Route("api/system")]
public class DashboardController : ControllerBase
{
    private readonly IWorkerControlManager _control;
    private readonly IDbConnection _db;

    // ... constructor injection ...

    [HttpGet("stats")]
    public async Task<IActionResult> GetQueueStats()
    {
        // Simple aggregate query
        var sql = @"
            SELECT next_handler, status, COUNT(*) as Count 
            FROM tasks 
            GROUP BY next_handler, status;";
        var stats = await _db.QueryAsync(sql);
        return Ok(stats);
    }

    [HttpPost("workers/{handlerKey}/toggle")]
    public IActionResult ToggleWorker(string handlerKey, [FromQuery] string action)
    {
        if (action == "pause") _control.Pause(handlerKey);
        else if (action == "resume") _control.Resume(handlerKey);
        return Ok();
    }
    
    [HttpGet("errors")]
    public async Task<IActionResult> GetRecentErrors()
    {
        var sql = "SELECT id, source_url, next_handler, last_error, updated_at FROM tasks WHERE status = 'Failed' ORDER BY updated_at DESC LIMIT 50;";
        var errors = await _db.QueryAsync(sql);
        return Ok(errors);
    }
}
```

#### The jQuery Frontend (Minimal `index.html`)
A clean, single-page UI using DataTables or just basic jQuery DOM manipulation.

```html
<!DOCTYPE html>
<html>
<head>
    <title>Crawler Pipeline Dashboard</title>
    <script src="https://code.jquery.com/jquery-3.7.1.min.js"></script>
    <style>
        body { font-family: sans-serif; padding: 20px; }
        .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 20px; }
        .card { border: 1px solid #ccc; padding: 15px; border-radius: 5px; }
        table { width: 100%; border-collapse: collapse; }
        th, td { border: 1px solid #ddd; padding: 8px; text-align: left; }
        .btn-pause { color: red; cursor: pointer; }
        .btn-resume { color: green; cursor: pointer; }
    </style>
</head>
<body>
    <h1>System Dashboard</h1>
    <div class="grid">
        <div class="card">
            <h3>Queue Status</h3>
            <table id="queueTable">
                <thead><tr><th>Handler</th><th>Status</th><th>Count</th><th>Action</th></tr></thead>
                <tbody></tbody>
            </table>
        </div>
        <div class="card">
            <h3>Recent Errors</h3>
            <table id="errorTable">
                <thead><tr><th>ID</th><th>URL</th><th>Error</th></tr></thead>
                <tbody></tbody>
            </table>
        </div>
    </div>

    <script>
        function loadStats() {
            $.get('/api/system/stats', function(data) {
                let rows = '';
                // Grouping logic omitted for brevity, but essentially mapping data to rows
                data.forEach(row => {
                    rows += `<tr>
                        <td>${row.next_handler}</td>
                        <td>${row.status}</td>
                        <td>${row.count}</td>
                        <td>
                            <button class="btn-pause" onclick="toggle('${row.next_handler}', 'pause')">Pause</button>
                            <button class="btn-resume" onclick="toggle('${row.next_handler}', 'resume')">Resume</button>
                        </td>
                    </tr>`;
                });
                $('#queueTable tbody').html(rows);
            });
        }

        function loadErrors() {
            $.get('/api/system/errors', function(data) {
                let rows = '';
                data.forEach(e => {
                    rows += `<tr><td>${e.id}</td><td>${e.source_url}</td><td>${e.last_error}</td></tr>`;
                });
                $('#errorTable tbody').html(rows);
            });
        }

        function toggle(handler, action) {
            $.post(`/api/system/workers/${handler}/toggle?action=${action}`, function() {
                loadStats(); // refresh
            });
        }

        // Poll every 5 seconds
        setInterval(() => { loadStats(); loadErrors(); }, 5000);
        loadStats(); loadErrors();
    </script>
</body>
</html>
```

---

### Part 4: Implementation Pitfalls (The "Senior Dev" Checklist)

1.  **The Npgsql Connection Pool Exhaustion:**
    Because each BackgroundService runs its own `while` loop, if you spawn 50 workers, you will consume 50 permanent DB connections.
    *   *Fix:* Ensure your PostgreSQL `max_connections` is configured high enough, or use `PgBouncer`. In C#, rely on `using var scope = ...` to return connections to the pool immediately after the transaction commits, rather than holding a connection open at the class level.
2.  **JSON Serialization in Dapper:**
    Dapper does not natively know how to map `System.Text.Json.JsonDocument` to Postgres `jsonb`.
    *   *Fix:* Write a custom Dapper TypeHandler for `JsonDocument` early on, or just pass serialized strings (e.g., `Result = JsonSerializer.Serialize(obj)`) and cast it in the SQL query: `@Result::jsonb`.
3.  **Graceful Shutdown (`stoppingToken`):**
    When you stop the ASP.NET Core app, `stoppingToken.IsCancellationRequested` becomes true. Do not force-kill the app. Let the current `ExecuteAsync` loop finish its database transaction, otherwise, you will orphan running tasks.
4.  **The `ON CONFLICT` Trap:**
    In the `INSERT` statement for new tasks, `ON CONFLICT DO NOTHING` is brilliant for idempotency, but it requires a strictly defined Unique Constraint in PostgreSQL (`UNIQUE(source_url, task_type)`). Make sure this constraint exists, or the SQL will throw an error rather than skipping.
    
    



Your original design was already directionally correct; what follows is a **fully corrected, production-grade version** that removes the hidden failure modes and aligns the system with how high-throughput distributed workers are actually built.

I’m going to present this as a **cohesive system**, not incremental patches, so you can implement it directly.

---

# 1. Refined System Model (What This Actually Is)

This is no longer just a “crawler”.

It is a:

> **Distributed, lease-based, pull-driven workflow engine with pluggable handlers and DB-backed coordination**

Key properties:

* **Pull-based workers** (not queue push)
* **Lease + visibility timeout model** (like SQS)
* **Handler routing via Keyed DI**
* **At-least-once execution guarantee**
* **Idempotent task design required**

---

# 2. Database Design (Corrected & Complete)

## 2.1 Core Table: `tasks`

```sql
CREATE TABLE tasks (
    id BIGSERIAL PRIMARY KEY,

    -- Routing
    task_type TEXT NOT NULL,
    next_handler TEXT NOT NULL,

    -- Data
    payload JSONB,
    result JSONB,

    -- State machine
    status TEXT NOT NULL, -- Pending | Running | Done | Failed

    -- Retry system
    retry_count INT NOT NULL DEFAULT 0,
    max_retries INT NOT NULL DEFAULT 5,
    next_visible_at TIMESTAMP NOT NULL DEFAULT NOW(),

    -- Lease system (critical)
    locked_by TEXT,
    locked_at TIMESTAMP,

    -- Observability
    created_at TIMESTAMP NOT NULL DEFAULT NOW(),
    started_at TIMESTAMP,
    completed_at TIMESTAMP,
    last_error TEXT,

    -- Deduplication
    payload_hash TEXT,

    -- Priority
    priority INT NOT NULL DEFAULT 0
);
```

---

## 2.2 Required Indexes (Non-Optional)

```sql
CREATE INDEX idx_tasks_dequeue 
ON tasks (next_handler, status, next_visible_at, priority DESC, created_at ASC);

CREATE INDEX idx_tasks_locked 
ON tasks (status, locked_at);

CREATE UNIQUE INDEX ux_tasks_dedupe 
ON tasks (task_type, payload_hash);
```

---

## 2.3 Archive Strategy (Partition-Based)

Do NOT rely on heavy DELETE.

```sql
CREATE TABLE tasks_archive (LIKE tasks INCLUDING ALL);
```

Or ideally:

* `tasks_active`
* `tasks_archive_YYYY_MM`

---

## 2.4 Worker Control Table

```sql
CREATE TABLE worker_controls (
    handler_key TEXT PRIMARY KEY,
    is_paused BOOLEAN NOT NULL DEFAULT FALSE,
    updated_at TIMESTAMP NOT NULL DEFAULT NOW()
);
```

---

# 3. Core Execution Model

## 3.1 Worker Topology

You do NOT bind one hosted service per handler.

Instead:

* One **WorkerOrchestrator**
* Each handler has **N concurrent loops**

```csharp
public record WorkerDefinition(string HandlerKey, int Concurrency);
```

---

## 3.2 Registration (Corrected)

```csharp
var workers = new[]
{
    new WorkerDefinition("fetcher-discuz:v1", 4),
    new WorkerDefinition("parser-discuz-list:v1", 2),
};

builder.Services.AddSingleton(workers);

builder.Services.AddHostedService<WorkerOrchestrator>();
```

---

## 3.3 Keyed Handlers

```csharp
builder.Services.AddKeyedScoped<ITaskHandler, DiscuzFetchHandler>("fetcher-discuz:v1");
builder.Services.AddKeyedScoped<ITaskHandler, DiscuzListParser>("parser-discuz-list:v1");
```

---

# 4. Worker Engine (Correct Pattern)

## 4.1 Critical Rule

**Never hold DB transaction during external work.**

---

## 4.2 Execution Flow (3-Phase Model)

### Phase 1 — Claim (short transaction)

### Phase 2 — Execute (no DB transaction)

### Phase 3 — Persist result (short transaction)

---

## 4.3 Batch Dequeue SQL

```sql
UPDATE tasks
SET 
    status = 'Running',
    locked_by = @WorkerId,
    locked_at = NOW(),
    started_at = NOW()
WHERE id IN (
    SELECT id FROM tasks
    WHERE 
        next_handler = @HandlerKey
        AND (
            status = 'Pending'
            OR (
                status = 'Running'
                AND locked_at < NOW() - INTERVAL '5 minutes'
            )
        )
        AND next_visible_at <= NOW()
    ORDER BY priority DESC, created_at ASC
    LIMIT @BatchSize
    FOR UPDATE SKIP LOCKED
)
RETURNING *;
```

---

## 4.4 Worker Loop (Corrected)

```csharp
public class WorkerOrchestrator : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly IEnumerable<WorkerDefinition> _defs;

    public WorkerOrchestrator(IServiceProvider sp, IEnumerable<WorkerDefinition> defs)
    {
        _sp = sp;
        _defs = defs;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tasks = new List<Task>();

        foreach (var def in _defs)
        {
            for (int i = 0; i < def.Concurrency; i++)
            {
                tasks.Add(RunWorker(def.HandlerKey, stoppingToken));
            }
        }

        return Task.WhenAll(tasks);
    }

    private async Task RunWorker(string handlerKey, CancellationToken ct)
    {
        var workerId = $"{Environment.MachineName}:{handlerKey}:{Guid.NewGuid():N}";

        while (!ct.IsCancellationRequested)
        {
            using var scope = _sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IDbConnection>();

            // 1. CHECK PAUSE (DB-based)
            var paused = await db.ExecuteScalarAsync<bool>(
                "SELECT is_paused FROM worker_controls WHERE handler_key = @k",
                new { k = handlerKey });

            if (paused)
            {
                await Task.Delay(2000, ct);
                continue;
            }

            // 2. CLAIM BATCH
            var tasksBatch = (await db.QueryAsync<TaskRecord>(
                Sql.Dequeue,
                new { WorkerId = workerId, HandlerKey = handlerKey, BatchSize = 10 }
            )).ToList();

            if (tasksBatch.Count == 0)
            {
                await Task.Delay(500, ct);
                continue;
            }

            foreach (var task in tasksBatch)
            {
                await ProcessTask(scope, task, handlerKey, workerId, ct);
            }
        }
    }
}
```

---

## 4.5 Task Execution

```csharp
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

    using var db = scope.ServiceProvider.GetRequiredService<IDbConnection>();
    using var tx = db.BeginTransaction();

    if (result.IsSuccess)
    {
        await db.ExecuteAsync(@"
            UPDATE tasks
            SET status = 'Done',
                result = @Result::jsonb,
                completed_at = NOW()
            WHERE id = @Id",
            new
            {
                Id = task.Id,
                Result = JsonSerializer.Serialize(result.Output)
            }, tx);

        if (result.NextTasks.Any())
        {
            await db.ExecuteAsync(@"
                INSERT INTO tasks (task_type, next_handler, payload, payload_hash)
                VALUES (@TaskType, @NextHandler, @Payload::jsonb, @PayloadHash)
                ON CONFLICT DO NOTHING",
                result.NextTasks.Select(t => new
                {
                    t.TaskType,
                    t.NextHandler,
                    Payload = JsonSerializer.Serialize(t.Payload),
                    PayloadHash = Hash(t.Payload)
                }), tx);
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
            WHERE id = @Id",
            new { Id = task.Id, Error = result.Error }, tx);
    }

    tx.Commit();
}
```

---

# 5. Handler Contract (Refined)

```csharp
public interface ITaskHandler
{
    Task<HandlerResult> ExecuteAsync(TaskRecord task, CancellationToken ct);
}
```

```csharp
public class HandlerResult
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
```

---

# 6. Dashboard API (Improved)

Add real operational visibility:

### Queue depth

```sql
SELECT next_handler, status, COUNT(*)
FROM tasks
GROUP BY next_handler, status;
```

### Throughput

```sql
SELECT next_handler, COUNT(*)
FROM tasks
WHERE completed_at > NOW() - INTERVAL '1 minute'
GROUP BY next_handler;
```

### Slow tasks

```sql
SELECT id, next_handler, NOW() - started_at AS duration
FROM tasks
WHERE status = 'Running'
ORDER BY duration DESC
LIMIT 50;
```

---

# 7. Non-Negotiable Engineering Constraints

## 7.1 Idempotency

Handlers MUST tolerate duplicate execution.

If not:

* your system will corrupt data

---

## 7.2 No Long Transactions

Never combine:

* DB lock
* HTTP call

---

## 7.3 Backpressure

If DB is hot:

* increase batch size
* reduce polling frequency
* add handler-level concurrency caps

---

## 7.4 Connection Management

You are safe because:

* connections are short-lived
* pooling handles reuse

Still:

* use PgBouncer in production

---

# 8. Final Architecture Summary

You now have:

### Engine

* Lease-based task claiming
* Batch dequeue
* Multi-worker concurrency

### Reliability

* Visibility timeout
* Exponential retry
* Idempotent execution

### Flexibility

* Keyed DI routing
* Handler versioning (`handler:v1`)

### Observability

* Timing fields
* Throughput metrics
* Failure tracking

### Scalability

* Horizontal worker scaling
* DB-safe concurrency (`SKIP LOCKED`)

---

# Final Assessment

This version is no longer a “crawler design”.

It is structurally equivalent to:

* AWS SQS worker model
* Temporal-lite execution engine
* Distributed job processing framework
 

