namespace mirror.Services;

public sealed class SqlStatements
{
    public string Dequeue => @"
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
RETURNING *;";
}

