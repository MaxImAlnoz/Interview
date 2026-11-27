-- InterviewForge: PostgreSQL DDL (по v1.2 + патч v1.3)
-- Идентификаторы: uuid; перечисления: text + CHECK (удобно для EF Core).

CREATE EXTENSION IF NOT EXISTS pgcrypto;

-- ───────────── Профили и каталог ─────────────
CREATE TABLE test_profile (
    id          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name        text NOT NULL,
    role        text NOT NULL,
    target_level text NOT NULL CHECK (target_level IN ('Junior','Middle','Senior')),
    created_at  timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE technology (
    id   uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name text NOT NULL UNIQUE
);

CREATE TABLE profile_technology (
    profile_id    uuid NOT NULL REFERENCES test_profile(id) ON DELETE CASCADE,
    technology_id uuid NOT NULL REFERENCES technology(id),
    PRIMARY KEY (profile_id, technology_id)
);

-- ───────────── Матрица ─────────────
CREATE TABLE competency (
    id          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    code        text NOT NULL UNIQUE,
    name        text NOT NULL,
    is_critical boolean NOT NULL DEFAULT false
);

CREATE TABLE criterion (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    competency_id uuid NOT NULL REFERENCES competency(id),
    level         text NOT NULL CHECK (level IN ('Junior','Middle','Senior')),
    dimension     text NOT NULL CHECK (dimension IN ('K','P','E','A')),
    bundle_group  text NULL
);

CREATE TABLE criterion_version (
    id                uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    criterion_id      uuid NOT NULL REFERENCES criterion(id),
    version           int  NOT NULL CHECK (version > 0),
    statement         text NOT NULL,
    weight            numeric(6,3) NOT NULL CHECK (weight > 0),
    is_critical       boolean NOT NULL DEFAULT false,
    typical_errors    jsonb NOT NULL DEFAULT '[]',
    fallback_question text NULL,
    status            text NOT NULL CHECK (status IN ('draft','review','approved','deprecated','disputed')),
    review_status     text NOT NULL DEFAULT 'unreviewed'
                      CHECK (review_status IN ('unreviewed','internally_reviewed','expert_reviewed')),
    git_commit        text NULL,
    content_hash      text NULL,
    UNIQUE (criterion_id, version)
);

-- Допустимость критерия по профилю: отсутствие записей в измерении означает «без ограничения».
CREATE TABLE criterion_role (
    criterion_id uuid NOT NULL REFERENCES criterion(id) ON DELETE CASCADE,
    role_key     text NOT NULL CHECK (length(trim(role_key)) > 0),
    PRIMARY KEY (criterion_id, role_key)
);
CREATE INDEX ix_criterion_role_key ON criterion_role (role_key, criterion_id);

CREATE TABLE criterion_technology (
    criterion_id  uuid NOT NULL REFERENCES criterion(id) ON DELETE CASCADE,
    technology_id uuid NOT NULL REFERENCES technology(id) ON DELETE CASCADE,
    PRIMARY KEY (criterion_id, technology_id)
);
CREATE INDEX ix_criterion_technology_technology ON criterion_technology (technology_id, criterion_id);

CREATE TABLE criterion_review (
    id                   uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    criterion_version_id uuid NOT NULL REFERENCES criterion_version(id),
    reviewer_user_id     uuid NULL,
    reviewer             text NOT NULL,
    verdict              text NOT NULL,
    comment              text NULL,
    created_at           timestamptz NOT NULL DEFAULT now()
);

-- ───────────── Интервью ─────────────
CREATE TABLE interview (
    id                   uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    profile_id           uuid NOT NULL REFERENCES test_profile(id),
    owner_user_id        uuid NULL,
    client_request_id    uuid NOT NULL,
    access_token_hash    bytea NULL,
    status               text NOT NULL DEFAULT 'active'
                         CHECK (status IN ('active','finishing','completed','failed')),
    finish_reason        text NULL
                         CHECK (finish_reason IN ('coverage_reached','max_turns','user_requested',
                                                  'generation_failed','routing_failed','idle')),
    failure_reason       text NULL,
    profile_snapshot     jsonb NOT NULL,
    config_snapshot      jsonb NOT NULL,
    last_activity_at     timestamptz NOT NULL DEFAULT now(),
    last_event_seq       bigint NOT NULL DEFAULT 0 CHECK (last_event_seq >= 0),
    finishing_since      timestamptz NULL,
    finalize_deadline_at timestamptz NULL,
    completed_at         timestamptz NULL,
    created_at           timestamptz NOT NULL DEFAULT now(),
    UNIQUE (profile_id, client_request_id),
    CHECK (status <> 'finishing' OR (finish_reason IS NOT NULL AND finalize_deadline_at IS NOT NULL))
);
CREATE INDEX ix_interview_status_activity ON interview (status, last_activity_at);

CREATE TABLE turn (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    interview_id    uuid NOT NULL REFERENCES interview(id) ON DELETE CASCADE,
    seq             int  NOT NULL CHECK (seq > 0),
    status          text NOT NULL
                    CHECK (status IN ('generating','awaiting_answer','routing','completed','failed','abandoned')),
    criterion_id    uuid NULL REFERENCES criterion(id),
    action          text NULL CHECK (action IN ('new','follow_up')),
    question_text   text NULL,
    question_source text NULL CHECK (question_source IN ('ai','fallback')),
    planning_snapshot jsonb NULL,
    routing_skipped boolean NOT NULL DEFAULT false,
    routing_covered boolean NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    UNIQUE (interview_id, seq),
    CHECK (status NOT IN ('awaiting_answer','routing') OR question_text IS NOT NULL)
);
-- не более одного незавершённого хода на интервью
CREATE UNIQUE INDEX ux_turn_one_open
    ON turn (interview_id)
    WHERE status IN ('generating','awaiting_answer','routing');

CREATE TABLE turn_criterion (
    turn_id             uuid NOT NULL REFERENCES turn(id) ON DELETE CASCADE,
    criterion_id        uuid NOT NULL REFERENCES criterion(id),
    criterion_version_id uuid NOT NULL REFERENCES criterion_version(id),
    PRIMARY KEY (turn_id, criterion_id)
);

CREATE TABLE answer (
    id                uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    interview_id      uuid NOT NULL REFERENCES interview(id) ON DELETE CASCADE,
    turn_id           uuid NOT NULL UNIQUE REFERENCES turn(id),
    client_message_id uuid NOT NULL,
    text              text NOT NULL,
    text_normalized   text NOT NULL,
    accepted_at       timestamptz NOT NULL DEFAULT now(),
    UNIQUE (interview_id, client_message_id)
);

CREATE TABLE interview_event (
    interview_id uuid   NOT NULL REFERENCES interview(id) ON DELETE CASCADE,
    seq          bigint NOT NULL,
    type         text   NOT NULL,
    payload      jsonb  NOT NULL DEFAULT '{}',
    created_at   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (interview_id, seq)
);

CREATE TABLE interview_criterion_coverage (
    interview_id    uuid NOT NULL REFERENCES interview(id) ON DELETE CASCADE,
    criterion_id    uuid NOT NULL REFERENCES criterion(id),
    criterion_version_id uuid NOT NULL REFERENCES criterion_version(id),
    required        boolean NOT NULL DEFAULT true,
    followups_used  int NOT NULL DEFAULT 0 CHECK (followups_used BETWEEN 0 AND 2),
    routing_covered boolean NOT NULL DEFAULT false,
    final_covered   boolean NULL,   -- считается только при финализации
    PRIMARY KEY (interview_id, criterion_id)
);

-- ───────────── Маршрутизация и оценка ─────────────
CREATE TABLE routing_assessment (
    id        uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    answer_id uuid NOT NULL UNIQUE REFERENCES answer(id),
    result    jsonb NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE evaluation_result (
    id                   uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    answer_id            uuid NOT NULL REFERENCES answer(id),
    criterion_id         uuid NOT NULL REFERENCES criterion(id),
    criterion_version_id uuid NOT NULL REFERENCES criterion_version(id),
    coverage_status      text NOT NULL CHECK (coverage_status IN ('revealed','partial','not_revealed','skipped')),
    s                    numeric(3,2) NULL CHECK (s IN (0, 0.5, 1)),
    factual_errors       jsonb NOT NULL DEFAULT '[]',
    evidence_fragments   jsonb NOT NULL DEFAULT '[]',
    explanation          text NULL,
    prompt_version       text NOT NULL,
    state                text NOT NULL DEFAULT 'final' CHECK (state IN ('final')),
    is_late              boolean NOT NULL DEFAULT false,
    applied_at           timestamptz NULL,
    created_at           timestamptz NOT NULL DEFAULT now(),
    UNIQUE (answer_id, criterion_id),
    CHECK ((coverage_status = 'skipped') = (s IS NULL))
);

CREATE TABLE evaluation_error (
    id         uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    answer_id  uuid NOT NULL REFERENCES answer(id),
    job_id     uuid NULL,
    attempt    int  NOT NULL,
    code       text NOT NULL,
    details    jsonb NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE evidence_event (
    id                   bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    result_id            uuid NOT NULL UNIQUE REFERENCES evaluation_result(id),
    idempotency_key      text NOT NULL UNIQUE,
    profile_id           uuid NOT NULL REFERENCES test_profile(id),
    interview_id         uuid NOT NULL REFERENCES interview(id),
    criterion_id         uuid NOT NULL REFERENCES criterion(id),
    criterion_version_id uuid NOT NULL REFERENCES criterion_version(id),
    competency_id        uuid NOT NULL REFERENCES competency(id),
    dimension            text NOT NULL CHECK (dimension IN ('K','P','E','A')),
    level                text NOT NULL CHECK (level IN ('Junior','Middle','Senior')),
    s_raw                numeric(3,2) NOT NULL,
    s_eff                numeric(4,3) NOT NULL CHECK (s_eff BETWEEN 0 AND 1),
    k                    numeric(8,5) NOT NULL CHECK (k > 0),
    calculation_version  text NOT NULL,
    state                text NOT NULL DEFAULT 'applied',
    created_at           timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_evidence_group ON evidence_event (profile_id, competency_id, dimension, level);

-- ───────────── Профильные кэши ─────────────
CREATE TABLE user_competency (
    profile_id    uuid NOT NULL REFERENCES test_profile(id),
    competency_id uuid NOT NULL REFERENCES competency(id),
    summary       jsonb NOT NULL DEFAULT '{}',
    updated_at    timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (profile_id, competency_id)
);

CREATE TABLE competency_mastery_cache (
    profile_id            uuid NOT NULL REFERENCES test_profile(id),
    competency_id         uuid NOT NULL REFERENCES competency(id),
    dimension             text NOT NULL CHECK (dimension IN ('K','P','E','A')),
    level                 text NOT NULL CHECK (level IN ('Junior','Middle','Senior')),
    alpha                 double precision NOT NULL,
    beta                  double precision NOT NULL,
    as_of                 timestamptz NOT NULL,
    last_applied_event_id bigint NULL,
    calculation_version   text NOT NULL,
    last_recalculated_at  timestamptz NOT NULL DEFAULT now(),
    distinct_sessions     int NOT NULL DEFAULT 0 CHECK (distinct_sessions >= 0),
    PRIMARY KEY (profile_id, competency_id, dimension, level)  -- порядок блокировки
);

-- ───────────── Очередь ─────────────
CREATE TABLE background_job (
    id             uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    job_type       text NOT NULL
                   CHECK (job_type IN ('generate_turn','route_answer','evaluate_answer','finalize_interview','build_report')),
    interview_id   uuid NULL REFERENCES interview(id),
    payload        jsonb NOT NULL DEFAULT '{}',
    status         text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','running','succeeded','dead')),
    dedupe_key     text NOT NULL UNIQUE,
    attempts       int NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    max_attempts   int NOT NULL CHECK (max_attempts > 0),
    defer_count    int NOT NULL DEFAULT 0 CHECK (defer_count >= 0),
    recovery_count int NOT NULL DEFAULT 0 CHECK (recovery_count >= 0),
    run_after      timestamptz NOT NULL DEFAULT now(),
    locked_by      text NULL,
    locked_until   timestamptz NULL,
    lease_token    bigint NOT NULL DEFAULT 0,
    last_error     text NULL,
    handled_at     timestamptz NULL,
    created_at     timestamptz NOT NULL DEFAULT now(),
    updated_at     timestamptz NOT NULL DEFAULT now(),
    CHECK (attempts <= max_attempts),
    CHECK (status <> 'running' OR (locked_by IS NOT NULL AND locked_until IS NOT NULL))
);
CREATE INDEX ix_job_pending ON background_job (run_after) WHERE status = 'pending';
CREATE INDEX ix_job_running ON background_job (locked_until) WHERE status = 'running';
CREATE INDEX ix_job_dead_unhandled ON background_job (job_type) WHERE status = 'dead' AND handled_at IS NULL;
CREATE INDEX ix_job_interview ON background_job (interview_id, job_type);

CREATE TABLE ai_request_log (
    id             uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    job_id         uuid NULL REFERENCES background_job(id),
    interview_id   uuid NULL REFERENCES interview(id),
    purpose        text NOT NULL CHECK (purpose IN ('routing','interview','evaluation','task_generation','report')),
    provider       text NOT NULL,
    model          text NOT NULL,
    prompt_version text NOT NULL,
    status         text NOT NULL,
    tokens_input   int NULL,
    tokens_output  int NULL,
    cost           numeric(12,6) NULL,
    duration_ms    int NULL,
    error_code     text NULL,
    created_at     timestamptz NOT NULL DEFAULT now(),
    completed_at   timestamptz NULL
);

CREATE TABLE ai_request_payload (
    request_id uuid PRIMARY KEY REFERENCES ai_request_log(id) ON DELETE CASCADE,
    request    jsonb NOT NULL,
    response   jsonb NULL
);

-- ───────────── Отчёт ─────────────
CREATE TABLE interview_report (
    interview_id           uuid NOT NULL REFERENCES interview(id),
    report_version         int  NOT NULL CHECK (report_version > 0),
    snapshot               jsonb NOT NULL,                 -- immutable детерминированная часть
    narrative              text NULL,
    narrative_status       text NOT NULL DEFAULT 'pending' CHECK (narrative_status IN ('pending','ready','unavailable')),
    narrative_error        text NULL,
    deterministic_ready_at timestamptz NOT NULL DEFAULT now(),
    narrative_ready_at     timestamptz NULL,
    PRIMARY KEY (interview_id, report_version)
);

-- ───────────── Административная авторизация (coursework extension) ─────────────
CREATE TABLE app_user (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    email text NOT NULL,
    normalized_email text NOT NULL UNIQUE,
    display_name text NOT NULL,
    password_hash text NOT NULL,
    failed_login_count integer NOT NULL DEFAULT 0 CHECK (failed_login_count >= 0),
    locked_until timestamptz NULL,
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);
ALTER TABLE criterion_review ADD CONSTRAINT fk_criterion_review_app_user
    FOREIGN KEY (reviewer_user_id) REFERENCES app_user(id) ON DELETE RESTRICT;
CREATE UNIQUE INDEX ix_criterion_review_version_reviewer
    ON criterion_review(criterion_version_id,reviewer_user_id);
CREATE TABLE app_role (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    code text NOT NULL UNIQUE,
    name text NOT NULL
);
CREATE TABLE app_user_role (
    user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
    role_id uuid NOT NULL REFERENCES app_role(id) ON DELETE CASCADE,
    PRIMARY KEY (user_id, role_id)
);
CREATE TABLE app_session (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
    token_hash bytea NOT NULL UNIQUE,
    created_at timestamptz NOT NULL DEFAULT now(),
    expires_at timestamptz NOT NULL,
    revoked_at timestamptz NULL,
    CHECK (expires_at > created_at)
);
ALTER TABLE interview ADD CONSTRAINT fk_interview_owner_user
    FOREIGN KEY (owner_user_id) REFERENCES app_user(id) ON DELETE SET NULL;
CREATE INDEX ix_app_session_user_active ON app_session(user_id, expires_at) WHERE revoked_at IS NULL;
INSERT INTO app_role(code,name) VALUES
    ('admin','Администратор'),
    ('catalog_editor','Редактор каталога'),
    ('expert_reviewer','Эксперт проверяющий'),
    ('candidate','Кандидат');
CREATE TABLE subscription_plan (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    code text NOT NULL UNIQUE,
    name text NOT NULL,
    monthly_interview_limit integer NOT NULL CHECK (monthly_interview_limit > 0),
    max_turns integer NOT NULL CHECK (max_turns BETWEEN 3 AND 30),
    allowed_modes text[] NOT NULL,
    price_rub integer NOT NULL DEFAULT 0 CHECK (price_rub >= 0),
    is_active boolean NOT NULL DEFAULT true
);
INSERT INTO subscription_plan(code,name,monthly_interview_limit,max_turns,allowed_modes,price_rub) VALUES
    ('free','Бесплатный',3,6,ARRAY['quick','practice'],0),
    ('plus','Плюс',30,12,ARRAY['quick','practice','mock'],199);
CREATE TABLE user_subscription (
    user_id uuid PRIMARY KEY REFERENCES app_user(id) ON DELETE CASCADE,
    plan_id uuid NOT NULL REFERENCES subscription_plan(id),
    started_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    activation_mode text NOT NULL DEFAULT 'coursework_demo' CHECK (activation_mode IN ('coursework_demo','payment'))
);
CREATE TABLE subscription_usage (
    user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
    period_start date NOT NULL,
    interviews_started integer NOT NULL DEFAULT 0 CHECK (interviews_started >= 0),
    PRIMARY KEY (user_id,period_start)
);
CREATE INDEX ix_interview_owner_created ON interview(owner_user_id, created_at DESC) WHERE owner_user_id IS NOT NULL;
