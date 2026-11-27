using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace InterviewForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "competency",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    code = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    is_critical = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_competency", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "technology",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_technology", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "test_profile",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    name = table.Column<string>(type: "text", nullable: false),
                    role = table.Column<string>(type: "text", nullable: false),
                    target_level = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_test_profile", x => x.id);
                    table.CheckConstraint("ck_test_profile_1", "target_level IN ('Junior','Middle','Senior')");
                });

            migrationBuilder.CreateTable(
                name: "criterion",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    competency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    level = table.Column<string>(type: "text", nullable: false),
                    dimension = table.Column<string>(type: "text", nullable: false),
                    bundle_group = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_criterion", x => x.id);
                    table.CheckConstraint("ck_criterion_1", "level IN ('Junior','Middle','Senior')");
                    table.CheckConstraint("ck_criterion_2", "dimension IN ('K','P','E','A')");
                    table.ForeignKey(
                        name: "FK_criterion_competency_competency_id",
                        column: x => x.competency_id,
                        principalTable: "competency",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "competency_mastery_cache",
                columns: table => new
                {
                    profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dimension = table.Column<string>(type: "text", nullable: false),
                    level = table.Column<string>(type: "text", nullable: false),
                    alpha = table.Column<double>(type: "double precision", nullable: false),
                    beta = table.Column<double>(type: "double precision", nullable: false),
                    as_of = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_applied_event_id = table.Column<long>(type: "bigint", nullable: true),
                    calculation_version = table.Column<string>(type: "text", nullable: false),
                    last_recalculated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    distinct_sessions = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_competency_mastery_cache", x => new { x.profile_id, x.competency_id, x.dimension, x.level });
                    table.CheckConstraint("ck_competency_mastery_cache_1", "dimension IN ('K','P','E','A')");
                    table.CheckConstraint("ck_competency_mastery_cache_2", "level IN ('Junior','Middle','Senior')");
                    table.CheckConstraint("ck_competency_mastery_cache_3", "distinct_sessions >= 0");
                    table.ForeignKey(
                        name: "FK_competency_mastery_cache_competency_competency_id",
                        column: x => x.competency_id,
                        principalTable: "competency",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_competency_mastery_cache_test_profile_profile_id",
                        column: x => x.profile_id,
                        principalTable: "test_profile",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "interview",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'active'"),
                    finish_reason = table.Column<string>(type: "text", nullable: true),
                    failure_reason = table.Column<string>(type: "text", nullable: true),
                    profile_snapshot = table.Column<string>(type: "jsonb", nullable: false),
                    config_snapshot = table.Column<string>(type: "jsonb", nullable: false),
                    last_activity_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    last_event_seq = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "0"),
                    finishing_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finalize_deadline_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_interview", x => x.id);
                    table.CheckConstraint("ck_interview_1", "status IN ('active','finishing','completed','failed')");
                    table.CheckConstraint("ck_interview_2", "finish_reason IN ('coverage_reached','max_turns','user_requested', 'generation_failed','routing_failed','idle')");
                    table.CheckConstraint("ck_interview_3", "last_event_seq >= 0");
                    table.CheckConstraint("ck_interview_4", "status <> 'finishing' OR (finish_reason IS NOT NULL AND finalize_deadline_at IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_interview_test_profile_profile_id",
                        column: x => x.profile_id,
                        principalTable: "test_profile",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "profile_technology",
                columns: table => new
                {
                    profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    technology_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_profile_technology", x => new { x.profile_id, x.technology_id });
                    table.ForeignKey(
                        name: "FK_profile_technology_technology_technology_id",
                        column: x => x.technology_id,
                        principalTable: "technology",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_profile_technology_test_profile_profile_id",
                        column: x => x.profile_id,
                        principalTable: "test_profile",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "user_competency",
                columns: table => new
                {
                    profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    summary = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_competency", x => new { x.profile_id, x.competency_id });
                    table.ForeignKey(
                        name: "FK_user_competency_competency_competency_id",
                        column: x => x.competency_id,
                        principalTable: "competency",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_user_competency_test_profile_profile_id",
                        column: x => x.profile_id,
                        principalTable: "test_profile",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "criterion_version",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    criterion_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    statement = table.Column<string>(type: "text", nullable: false),
                    weight = table.Column<decimal>(type: "numeric(6,3)", nullable: false),
                    is_critical = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    typical_errors = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'"),
                    fallback_question = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    review_status = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'unreviewed'"),
                    git_commit = table.Column<string>(type: "text", nullable: true),
                    content_hash = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_criterion_version", x => x.id);
                    table.CheckConstraint("ck_criterion_version_1", "version > 0");
                    table.CheckConstraint("ck_criterion_version_2", "weight > 0");
                    table.CheckConstraint("ck_criterion_version_3", "status IN ('draft','review','approved','deprecated','disputed')");
                    table.CheckConstraint("ck_criterion_version_4", "review_status IN ('unreviewed','internally_reviewed','expert_reviewed')");
                    table.ForeignKey(
                        name: "FK_criterion_version_criterion_criterion_id",
                        column: x => x.criterion_id,
                        principalTable: "criterion",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "background_job",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    job_type = table.Column<string>(type: "text", nullable: false),
                    interview_id = table.Column<Guid>(type: "uuid", nullable: true),
                    payload = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'"),
                    status = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'pending'"),
                    dedupe_key = table.Column<string>(type: "text", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    max_attempts = table.Column<int>(type: "integer", nullable: false),
                    defer_count = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    recovery_count = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    run_after = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    locked_by = table.Column<string>(type: "text", nullable: true),
                    locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    lease_token = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "0"),
                    last_error = table.Column<string>(type: "text", nullable: true),
                    handled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_background_job", x => x.id);
                    table.CheckConstraint("ck_background_job_1", "job_type IN ('generate_turn','route_answer','evaluate_answer','finalize_interview','build_report')");
                    table.CheckConstraint("ck_background_job_2", "status IN ('pending','running','succeeded','dead')");
                    table.CheckConstraint("ck_background_job_3", "attempts >= 0");
                    table.CheckConstraint("ck_background_job_4", "max_attempts > 0");
                    table.CheckConstraint("ck_background_job_5", "defer_count >= 0");
                    table.CheckConstraint("ck_background_job_6", "recovery_count >= 0");
                    table.CheckConstraint("ck_background_job_7", "attempts <= max_attempts");
                    table.CheckConstraint("ck_background_job_8", "status <> 'running' OR (locked_by IS NOT NULL AND locked_until IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_background_job_interview_interview_id",
                        column: x => x.interview_id,
                        principalTable: "interview",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "interview_criterion_coverage",
                columns: table => new
                {
                    interview_id = table.Column<Guid>(type: "uuid", nullable: false),
                    criterion_id = table.Column<Guid>(type: "uuid", nullable: false),
                    required = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "true"),
                    followups_used = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                    routing_covered = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    final_covered = table.Column<bool>(type: "boolean", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_interview_criterion_coverage", x => new { x.interview_id, x.criterion_id });
                    table.CheckConstraint("ck_interview_criterion_coverage_1", "followups_used BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "FK_interview_criterion_coverage_criterion_criterion_id",
                        column: x => x.criterion_id,
                        principalTable: "criterion",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_interview_criterion_coverage_interview_interview_id",
                        column: x => x.interview_id,
                        principalTable: "interview",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "interview_event",
                columns: table => new
                {
                    interview_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<long>(type: "bigint", nullable: false),
                    type = table.Column<string>(type: "text", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_interview_event", x => new { x.interview_id, x.seq });
                    table.ForeignKey(
                        name: "FK_interview_event_interview_interview_id",
                        column: x => x.interview_id,
                        principalTable: "interview",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "interview_report",
                columns: table => new
                {
                    interview_id = table.Column<Guid>(type: "uuid", nullable: false),
                    report_version = table.Column<int>(type: "integer", nullable: false),
                    snapshot = table.Column<string>(type: "jsonb", nullable: false),
                    narrative = table.Column<string>(type: "text", nullable: true),
                    narrative_status = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'pending'"),
                    narrative_error = table.Column<string>(type: "text", nullable: true),
                    deterministic_ready_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    narrative_ready_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_interview_report", x => new { x.interview_id, x.report_version });
                    table.CheckConstraint("ck_interview_report_1", "report_version > 0");
                    table.CheckConstraint("ck_interview_report_2", "narrative_status IN ('pending','ready','unavailable')");
                    table.ForeignKey(
                        name: "FK_interview_report_interview_interview_id",
                        column: x => x.interview_id,
                        principalTable: "interview",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "turn",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    interview_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    criterion_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "text", nullable: true),
                    question_text = table.Column<string>(type: "text", nullable: true),
                    question_source = table.Column<string>(type: "text", nullable: true),
                    planning_snapshot = table.Column<string>(type: "jsonb", nullable: true),
                    routing_skipped = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    routing_covered = table.Column<bool>(type: "boolean", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_turn", x => x.id);
                    table.CheckConstraint("ck_turn_1", "seq > 0");
                    table.CheckConstraint("ck_turn_2", "status IN ('generating','awaiting_answer','routing','completed','failed','abandoned')");
                    table.CheckConstraint("ck_turn_3", "action IN ('new','follow_up')");
                    table.CheckConstraint("ck_turn_4", "question_source IN ('ai','fallback')");
                    table.CheckConstraint("ck_turn_5", "status NOT IN ('awaiting_answer','routing') OR question_text IS NOT NULL");
                    table.ForeignKey(
                        name: "FK_turn_criterion_criterion_id",
                        column: x => x.criterion_id,
                        principalTable: "criterion",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_turn_interview_interview_id",
                        column: x => x.interview_id,
                        principalTable: "interview",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "criterion_review",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    criterion_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewer = table.Column<string>(type: "text", nullable: false),
                    verdict = table.Column<string>(type: "text", nullable: false),
                    comment = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_criterion_review", x => x.id);
                    table.ForeignKey(
                        name: "FK_criterion_review_criterion_version_criterion_version_id",
                        column: x => x.criterion_version_id,
                        principalTable: "criterion_version",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "ai_request_log",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    interview_id = table.Column<Guid>(type: "uuid", nullable: true),
                    purpose = table.Column<string>(type: "text", nullable: false),
                    provider = table.Column<string>(type: "text", nullable: false),
                    model = table.Column<string>(type: "text", nullable: false),
                    prompt_version = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    tokens_input = table.Column<int>(type: "integer", nullable: true),
                    tokens_output = table.Column<int>(type: "integer", nullable: true),
                    cost = table.Column<decimal>(type: "numeric(12,6)", nullable: true),
                    duration_ms = table.Column<int>(type: "integer", nullable: true),
                    error_code = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_request_log", x => x.id);
                    table.CheckConstraint("ck_ai_request_log_1", "purpose IN ('routing','interview','evaluation','task_generation','report')");
                    table.ForeignKey(
                        name: "FK_ai_request_log_background_job_job_id",
                        column: x => x.job_id,
                        principalTable: "background_job",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_ai_request_log_interview_interview_id",
                        column: x => x.interview_id,
                        principalTable: "interview",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "answer",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    interview_id = table.Column<Guid>(type: "uuid", nullable: false),
                    turn_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    text_normalized = table.Column<string>(type: "text", nullable: false),
                    accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_answer", x => x.id);
                    table.ForeignKey(
                        name: "FK_answer_interview_interview_id",
                        column: x => x.interview_id,
                        principalTable: "interview",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_answer_turn_turn_id",
                        column: x => x.turn_id,
                        principalTable: "turn",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "turn_criterion",
                columns: table => new
                {
                    turn_id = table.Column<Guid>(type: "uuid", nullable: false),
                    criterion_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_turn_criterion", x => new { x.turn_id, x.criterion_id });
                    table.ForeignKey(
                        name: "FK_turn_criterion_criterion_criterion_id",
                        column: x => x.criterion_id,
                        principalTable: "criterion",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_turn_criterion_turn_turn_id",
                        column: x => x.turn_id,
                        principalTable: "turn",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ai_request_payload",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request = table.Column<string>(type: "jsonb", nullable: false),
                    response = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_request_payload", x => x.request_id);
                    table.ForeignKey(
                        name: "FK_ai_request_payload_ai_request_log_request_id",
                        column: x => x.request_id,
                        principalTable: "ai_request_log",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "evaluation_error",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    answer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    code = table.Column<string>(type: "text", nullable: false),
                    details = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_evaluation_error", x => x.id);
                    table.ForeignKey(
                        name: "FK_evaluation_error_answer_answer_id",
                        column: x => x.answer_id,
                        principalTable: "answer",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "evaluation_result",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    answer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    criterion_id = table.Column<Guid>(type: "uuid", nullable: false),
                    criterion_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    coverage_status = table.Column<string>(type: "text", nullable: false),
                    s = table.Column<decimal>(type: "numeric(3,2)", nullable: true),
                    factual_errors = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'"),
                    evidence_fragments = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'"),
                    explanation = table.Column<string>(type: "text", nullable: true),
                    prompt_version = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'final'"),
                    is_late = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "false"),
                    applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_evaluation_result", x => x.id);
                    table.CheckConstraint("ck_evaluation_result_1", "coverage_status IN ('revealed','partial','not_revealed','skipped')");
                    table.CheckConstraint("ck_evaluation_result_2", "s IN (0, 0.5, 1)");
                    table.CheckConstraint("ck_evaluation_result_3", "state IN ('final')");
                    table.CheckConstraint("ck_evaluation_result_4", "(coverage_status = 'skipped') = (s IS NULL)");
                    table.ForeignKey(
                        name: "FK_evaluation_result_answer_answer_id",
                        column: x => x.answer_id,
                        principalTable: "answer",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_evaluation_result_criterion_criterion_id",
                        column: x => x.criterion_id,
                        principalTable: "criterion",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_evaluation_result_criterion_version_criterion_version_id",
                        column: x => x.criterion_version_id,
                        principalTable: "criterion_version",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "routing_assessment",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    answer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    result = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_routing_assessment", x => x.id);
                    table.ForeignKey(
                        name: "FK_routing_assessment_answer_answer_id",
                        column: x => x.answer_id,
                        principalTable: "answer",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "evidence_event",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    result_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "text", nullable: false),
                    profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    interview_id = table.Column<Guid>(type: "uuid", nullable: false),
                    criterion_id = table.Column<Guid>(type: "uuid", nullable: false),
                    criterion_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dimension = table.Column<string>(type: "text", nullable: false),
                    level = table.Column<string>(type: "text", nullable: false),
                    s_raw = table.Column<decimal>(type: "numeric(3,2)", nullable: false),
                    s_eff = table.Column<decimal>(type: "numeric(4,3)", nullable: false),
                    k = table.Column<decimal>(type: "numeric(8,5)", nullable: false),
                    calculation_version = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false, defaultValueSql: "'applied'"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_evidence_event", x => x.id);
                    table.CheckConstraint("ck_evidence_event_1", "dimension IN ('K','P','E','A')");
                    table.CheckConstraint("ck_evidence_event_2", "level IN ('Junior','Middle','Senior')");
                    table.CheckConstraint("ck_evidence_event_3", "s_eff BETWEEN 0 AND 1");
                    table.CheckConstraint("ck_evidence_event_4", "k > 0");
                    table.ForeignKey(
                        name: "FK_evidence_event_competency_competency_id",
                        column: x => x.competency_id,
                        principalTable: "competency",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_evidence_event_criterion_criterion_id",
                        column: x => x.criterion_id,
                        principalTable: "criterion",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_evidence_event_criterion_version_criterion_version_id",
                        column: x => x.criterion_version_id,
                        principalTable: "criterion_version",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_evidence_event_evaluation_result_result_id",
                        column: x => x.result_id,
                        principalTable: "evaluation_result",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_evidence_event_interview_interview_id",
                        column: x => x.interview_id,
                        principalTable: "interview",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_evidence_event_test_profile_profile_id",
                        column: x => x.profile_id,
                        principalTable: "test_profile",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_request_log_interview_id",
                table: "ai_request_log",
                column: "interview_id");

            migrationBuilder.CreateIndex(
                name: "IX_ai_request_log_job_id",
                table: "ai_request_log",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "IX_answer_interview_id_client_message_id",
                table: "answer",
                columns: new[] { "interview_id", "client_message_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_answer_turn_id",
                table: "answer",
                column: "turn_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_background_job_dedupe_key",
                table: "background_job",
                column: "dedupe_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_job_dead_unhandled",
                table: "background_job",
                column: "job_type",
                filter: "status = 'dead' AND handled_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_job_interview",
                table: "background_job",
                columns: new[] { "interview_id", "job_type" });

            migrationBuilder.CreateIndex(
                name: "ix_job_pending",
                table: "background_job",
                column: "run_after",
                filter: "status = 'pending'");

            migrationBuilder.CreateIndex(
                name: "ix_job_running",
                table: "background_job",
                column: "locked_until",
                filter: "status = 'running'");

            migrationBuilder.CreateIndex(
                name: "IX_competency_code",
                table: "competency",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_competency_mastery_cache_competency_id",
                table: "competency_mastery_cache",
                column: "competency_id");

            migrationBuilder.CreateIndex(
                name: "IX_criterion_competency_id",
                table: "criterion",
                column: "competency_id");

            migrationBuilder.CreateIndex(
                name: "IX_criterion_review_criterion_version_id",
                table: "criterion_review",
                column: "criterion_version_id");

            migrationBuilder.CreateIndex(
                name: "IX_criterion_version_criterion_id_version",
                table: "criterion_version",
                columns: new[] { "criterion_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_evaluation_error_answer_id",
                table: "evaluation_error",
                column: "answer_id");

            migrationBuilder.CreateIndex(
                name: "IX_evaluation_result_answer_id_criterion_id",
                table: "evaluation_result",
                columns: new[] { "answer_id", "criterion_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_evaluation_result_criterion_id",
                table: "evaluation_result",
                column: "criterion_id");

            migrationBuilder.CreateIndex(
                name: "IX_evaluation_result_criterion_version_id",
                table: "evaluation_result",
                column: "criterion_version_id");

            migrationBuilder.CreateIndex(
                name: "IX_evidence_event_competency_id",
                table: "evidence_event",
                column: "competency_id");

            migrationBuilder.CreateIndex(
                name: "IX_evidence_event_criterion_id",
                table: "evidence_event",
                column: "criterion_id");

            migrationBuilder.CreateIndex(
                name: "IX_evidence_event_criterion_version_id",
                table: "evidence_event",
                column: "criterion_version_id");

            migrationBuilder.CreateIndex(
                name: "IX_evidence_event_idempotency_key",
                table: "evidence_event",
                column: "idempotency_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_evidence_event_interview_id",
                table: "evidence_event",
                column: "interview_id");

            migrationBuilder.CreateIndex(
                name: "IX_evidence_event_result_id",
                table: "evidence_event",
                column: "result_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_evidence_group",
                table: "evidence_event",
                columns: new[] { "profile_id", "competency_id", "dimension", "level" });

            migrationBuilder.CreateIndex(
                name: "IX_interview_profile_id_client_request_id",
                table: "interview",
                columns: new[] { "profile_id", "client_request_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_interview_status_activity",
                table: "interview",
                columns: new[] { "status", "last_activity_at" });

            migrationBuilder.CreateIndex(
                name: "IX_interview_criterion_coverage_criterion_id",
                table: "interview_criterion_coverage",
                column: "criterion_id");

            migrationBuilder.CreateIndex(
                name: "IX_profile_technology_technology_id",
                table: "profile_technology",
                column: "technology_id");

            migrationBuilder.CreateIndex(
                name: "IX_routing_assessment_answer_id",
                table: "routing_assessment",
                column: "answer_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_technology_name",
                table: "technology",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_turn_criterion_id",
                table: "turn",
                column: "criterion_id");

            migrationBuilder.CreateIndex(
                name: "IX_turn_interview_id_seq",
                table: "turn",
                columns: new[] { "interview_id", "seq" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_turn_one_open",
                table: "turn",
                column: "interview_id",
                unique: true,
                filter: "status IN ('generating','awaiting_answer','routing')");

            migrationBuilder.CreateIndex(
                name: "IX_turn_criterion_criterion_id",
                table: "turn_criterion",
                column: "criterion_id");

            migrationBuilder.CreateIndex(
                name: "IX_user_competency_competency_id",
                table: "user_competency",
                column: "competency_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_request_payload");

            migrationBuilder.DropTable(
                name: "competency_mastery_cache");

            migrationBuilder.DropTable(
                name: "criterion_review");

            migrationBuilder.DropTable(
                name: "evaluation_error");

            migrationBuilder.DropTable(
                name: "evidence_event");

            migrationBuilder.DropTable(
                name: "interview_criterion_coverage");

            migrationBuilder.DropTable(
                name: "interview_event");

            migrationBuilder.DropTable(
                name: "interview_report");

            migrationBuilder.DropTable(
                name: "profile_technology");

            migrationBuilder.DropTable(
                name: "routing_assessment");

            migrationBuilder.DropTable(
                name: "turn_criterion");

            migrationBuilder.DropTable(
                name: "user_competency");

            migrationBuilder.DropTable(
                name: "ai_request_log");

            migrationBuilder.DropTable(
                name: "evaluation_result");

            migrationBuilder.DropTable(
                name: "technology");

            migrationBuilder.DropTable(
                name: "background_job");

            migrationBuilder.DropTable(
                name: "answer");

            migrationBuilder.DropTable(
                name: "criterion_version");

            migrationBuilder.DropTable(
                name: "turn");

            migrationBuilder.DropTable(
                name: "criterion");

            migrationBuilder.DropTable(
                name: "interview");

            migrationBuilder.DropTable(
                name: "competency");

            migrationBuilder.DropTable(
                name: "test_profile");
        }
    }
}
