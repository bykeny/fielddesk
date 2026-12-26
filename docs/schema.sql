-- FieldDesk MVP schema (PostgreSQL + pgvector)
-- Reference for the EF Core model: let EF migrations own the real database.
CREATE EXTENSION IF NOT EXISTS vector;

-- Devices ------------------------------------------------------------
CREATE TABLE device_models (
    id    int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    code  text NOT NULL UNIQUE,              -- 'TrackPro-X2'
    name  text NOT NULL
);

CREATE TABLE devices (
    id               uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    serial           text NOT NULL UNIQUE,   -- 'TPX2-00118'
    label            text NOT NULL,          -- 'Van 14', the customer's name for the vehicle
    device_model_id  int  NOT NULL REFERENCES device_models(id),
    firmware_version text NOT NULL,
    battery_percent  int CHECK (battery_percent BETWEEN 0 AND 100),
    last_error_code  text,
    last_seen_at     timestamptz,
    simulated_status jsonb NOT NULL DEFAULT '{}'  -- 'status' from seed/devices.json, read by GetDeviceStatus
);

-- Knowledge ----------------------------------------------------------
CREATE TABLE manuals (
    id              int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    device_model_id int  NOT NULL REFERENCES device_models(id),
    kind            text NOT NULL CHECK (kind IN ('Manual','KnownIssue')),
    title           text NOT NULL,
    source_path     text NOT NULL UNIQUE,
    content_hash    text NOT NULL            -- skip re-embedding unchanged files
);

CREATE TABLE manual_chunks (
    id              int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    manual_id       int  NOT NULL REFERENCES manuals(id) ON DELETE CASCADE,
    device_model_id int  NOT NULL REFERENCES device_models(id), -- copied for fast filtering
    ordinal         int  NOT NULL,
    source_key      text NOT NULL UNIQUE,    -- 'trackpro-x2/manual#e-204-sim-not-detected', stable across re-seeding
    heading         text NOT NULL,
    content         text NOT NULL,
    error_codes     text[] NOT NULL DEFAULT '{}',               -- {'E-204'}, filled by regex
    embedding       vector(1536) NOT NULL,                      -- must match your model
    search_vector   tsvector GENERATED ALWAYS AS
                    (to_tsvector('english', heading || ' ' || content)) STORED,
    UNIQUE (manual_id, ordinal)
);
CREATE INDEX ix_chunks_search ON manual_chunks USING gin (search_vector);
CREATE INDEX ix_chunks_codes  ON manual_chunks USING gin (error_codes);
-- No vector index yet: an exact scan is fast and fully accurate for a few hundred chunks.

-- Tickets ------------------------------------------------------------
CREATE TABLE tickets (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    subject         text NOT NULL,
    customer_email  text NOT NULL,
    device_id       uuid REFERENCES devices(id),        -- null until identified
    device_model_id int  REFERENCES device_models(id),
    category        text,
    urgency         text,
    status          text NOT NULL DEFAULT 'New' CHECK (status IN
                    ('New','Processing','AwaitingApproval','AwaitingCustomer','DraftReady','Escalated','Resolved')),
    created_at      timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_tickets_status ON tickets (status, created_at DESC);

-- Agent runs ---------------------------------------------------------
CREATE TABLE agent_runs (
    id             uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    ticket_id      uuid NOT NULL REFERENCES tickets(id) ON DELETE CASCADE,
    status         text NOT NULL DEFAULT 'Running' CHECK (status IN
                   ('Running','AwaitingApproval','Completed','Escalated','Failed')),
    outcome        text CHECK (outcome IN ('Draft','Clarify','ProposeAction','Escalate')), -- null while running or failed
    escalation_reason text,
    chat_history   json NOT NULL DEFAULT '[]',  -- json, NOT jsonb: key order matters
    step_count     int  NOT NULL DEFAULT 0,
    model          text NOT NULL,
    prompt_version text NOT NULL,
    input_tokens   int  NOT NULL DEFAULT 0,
    output_tokens  int  NOT NULL DEFAULT 0,
    error          text,
    started_at     timestamptz NOT NULL DEFAULT now(),
    finished_at    timestamptz
);
-- Only one active run per ticket
CREATE UNIQUE INDEX ux_runs_one_active ON agent_runs (ticket_id)
    WHERE status IN ('Running','AwaitingApproval');

-- Messages -----------------------------------------------------------
CREATE TABLE ticket_messages (
    id           uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    ticket_id    uuid NOT NULL REFERENCES tickets(id) ON DELETE CASCADE,
    agent_run_id uuid REFERENCES agent_runs(id),
    author       text NOT NULL CHECK (author IN ('Customer','Ai','Agent')),
    status       text NOT NULL CHECK (status IN ('Received','Draft','Sent','Rejected')),
    body         text NOT NULL,
    ai_body      text,                          -- original draft, kept if a human edits it
    decided_by   text,                          -- who sent or rejected the draft, or wrote the reply
    decided_at   timestamptz,
    created_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_messages_ticket ON ticket_messages (ticket_id, created_at);

CREATE TABLE message_citations (
    id          int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    message_id  uuid NOT NULL REFERENCES ticket_messages(id) ON DELETE CASCADE,
    chunk_id    int  REFERENCES manual_chunks(id) ON DELETE SET NULL,
    source_key  text NOT NULL,                  -- copied, so a citation keeps its key after re-seeding
    quoted_text text NOT NULL                   -- snapshot, survives re-seeding
);

-- Proposed actions + approval ------------------------------------------
CREATE TABLE proposed_actions (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(), -- also the idempotency key
    agent_run_id  uuid NOT NULL REFERENCES agent_runs(id) ON DELETE CASCADE,
    device_id     uuid NOT NULL REFERENCES devices(id),
    tool_call_id  text NOT NULL,
    tool_name     text NOT NULL,
    reason        text NOT NULL,
    status        text NOT NULL DEFAULT 'Pending' CHECK (status IN
                  ('Pending','Rejected','Expired','Executing','Succeeded','Failed','Unknown')),
    expires_at    timestamptz NOT NULL,
    decided_by    text,
    decided_at    timestamptz,
    decision_note text,
    result        text,
    created_at    timestamptz NOT NULL DEFAULT now(),
    UNIQUE (agent_run_id, tool_call_id),
    CHECK (status IN ('Pending','Expired') OR (decided_by IS NOT NULL AND decided_at IS NOT NULL))
);
CREATE INDEX ix_actions_pending ON proposed_actions (created_at) WHERE status = 'Pending';

-- Evaluation ---------------------------------------------------------
CREATE TABLE eval_runs (
    id             uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    git_commit     text,
    model          text NOT NULL,
    prompt_version text NOT NULL,
    started_at     timestamptz NOT NULL DEFAULT now(),
    finished_at    timestamptz
);

CREATE TABLE eval_results (
    id               int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    eval_run_id      uuid NOT NULL REFERENCES eval_runs(id) ON DELETE CASCADE,
    case_key         text NOT NULL,             -- matches evals/cases.json
    retrieval_hit    boolean,                   -- null when no source should exist
    triage_correct   boolean NOT NULL,
    outcome_correct  boolean NOT NULL,          -- draft / clarify / propose_action / escalate as expected
    citations_valid  boolean,
    latency_ms       int NOT NULL,
    input_tokens     int NOT NULL,
    output_tokens    int NOT NULL,
    notes            text,
    UNIQUE (eval_run_id, case_key)
);
