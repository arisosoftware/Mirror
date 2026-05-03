-- Core tables for the workflow engine (PostgreSQL).

CREATE TABLE IF NOT EXISTS tasks (
    id BIGSERIAL PRIMARY KEY,

    task_type TEXT NOT NULL,
    next_handler TEXT NOT NULL,

    payload JSONB,
    result JSONB,

    status TEXT NOT NULL, -- Pending | Running | Done | Failed

    retry_count INT NOT NULL DEFAULT 0,
    max_retries INT NOT NULL DEFAULT 5,
    next_visible_at TIMESTAMP NOT NULL DEFAULT NOW(),

    locked_by TEXT,
    locked_at TIMESTAMP,

    created_at TIMESTAMP NOT NULL DEFAULT NOW(),
    started_at TIMESTAMP,
    completed_at TIMESTAMP,
    last_error TEXT,

    payload_hash TEXT,
    priority INT NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS idx_tasks_dequeue
ON tasks (next_handler, status, next_visible_at, priority DESC, created_at ASC);

CREATE INDEX IF NOT EXISTS idx_tasks_locked
ON tasks (status, locked_at);

CREATE UNIQUE INDEX IF NOT EXISTS ux_tasks_dedupe
ON tasks (task_type, payload_hash);

CREATE TABLE IF NOT EXISTS tasks_archive (LIKE tasks INCLUDING ALL);

CREATE TABLE IF NOT EXISTS worker_controls (
    handler_key TEXT PRIMARY KEY,
    is_paused BOOLEAN NOT NULL DEFAULT FALSE,
    updated_at TIMESTAMP NOT NULL DEFAULT NOW()
);

