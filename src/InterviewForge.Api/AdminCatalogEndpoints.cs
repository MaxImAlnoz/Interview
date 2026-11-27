using System.Text.Json;
using Npgsql;

public sealed record AdminProfileRequest(string Name, string Role, string TargetLevel, string[] Technologies);
public sealed record AdminCompetencyRequest(string Code, string Name, bool IsCritical);
public sealed record AdminCriterionRequest(
    Guid CompetencyId,
    string Level,
    string Dimension,
    string Statement,
    decimal Weight,
    bool IsCritical,
    string? FallbackQuestion,
    string[] Roles,
    string[] Technologies);
public sealed record AdminReviewRequest(string Verdict, string? Comment);
public sealed record AdminUserRequest(string Email, string DisplayName, string Password, string[] Roles);

public static class AdminCatalogEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin").AddEndpointFilter<AdminAuthFilter>();
        var catalog = api.MapGroup("/admin").AddEndpointFilter<AdminAuthFilter>()
            .AddEndpointFilter(new AdminRoleFilter("admin", "catalog_editor"));
        var review = api.MapGroup("/admin").AddEndpointFilter<AdminAuthFilter>()
            .AddEndpointFilter(new AdminRoleFilter("admin", "catalog_editor", "expert_reviewer"));
        catalog.MapGet("/profiles", GetProfilesAsync);
        catalog.MapPost("/profiles", CreateProfileAsync);
        catalog.MapPut("/profiles/{id:guid}", UpdateProfileAsync);
        catalog.MapDelete("/profiles/{id:guid}", DeleteProfileAsync);
        catalog.MapGet("/competencies", GetCompetenciesAsync);
        catalog.MapPost("/competencies", CreateCompetencyAsync);
        review.MapGet("/criteria", GetCriteriaAsync);
        review.MapGet("/moderation/interviews", GetModerationQueueAsync);
        review.MapPost("/moderation/interviews/{id:guid}", ModerateInterviewAsync);
        catalog.MapPost("/criteria", CreateCriterionAsync);
        catalog.MapPost("/criteria/{id:guid}/versions", AddCriterionVersionAsync);
        review.MapPost("/criteria/{id:guid}/review", ReviewCriterionAsync);
        admin.MapGet("/users", GetUsersAsync);
        admin.MapGet("/users/{id:guid}/stats", GetUserStatsAsync);
        admin.MapPost("/users", CreateUserAsync);
    }

    private static async Task<IResult> GetProfilesAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var result = new List<object>();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT p.id,p.name,p.role,p.target_level,
                   COALESCE(jsonb_agg(t.name ORDER BY t.name) FILTER (WHERE t.id IS NOT NULL),'[]'::jsonb)::text
            FROM test_profile p LEFT JOIN profile_technology pt ON pt.profile_id=p.id
            LEFT JOIN technology t ON t.id=pt.technology_id
            GROUP BY p.id ORDER BY p.role,p.target_level,p.name
            """, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(new { id = reader.GetGuid(0), name = reader.GetString(1), role = reader.GetString(2), targetLevel = reader.GetString(3), technologies = JsonSerializer.Deserialize<string[]>(reader.GetString(4)) ?? [] });
        return Results.Ok(result);
    }

    private static async Task<IResult> CreateProfileAsync(AdminProfileRequest request, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!ValidProfile(request)) return Invalid("Name, role, valid target level, and at least one technology are required.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        Guid id;
        await using (var cmd = new NpgsqlCommand("INSERT INTO test_profile(name,role,target_level) VALUES(@name,@role,@level) RETURNING id", conn, tx))
        {
            AddProfileParameters(cmd, request);
            id = (Guid)(await cmd.ExecuteScalarAsync(ct))!;
        }
        await SaveTechnologiesAsync(conn, tx, id, request.Technologies, ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/admin/profiles/{id}", new { id });
    }

    private static async Task<IResult> UpdateProfileAsync(Guid id, AdminProfileRequest request, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!ValidProfile(request)) return Invalid("Name, role, valid target level, and at least one technology are required.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var cmd = new NpgsqlCommand("UPDATE test_profile SET name=@name,role=@role,target_level=@level WHERE id=@id", conn, tx))
        {
            AddProfileParameters(cmd, request);
            cmd.Parameters.AddWithValue("id", id);
            if (await cmd.ExecuteNonQueryAsync(ct) == 0) return Results.NotFound();
        }
        await using (var clear = new NpgsqlCommand("DELETE FROM profile_technology WHERE profile_id=@id", conn, tx))
        {
            clear.Parameters.AddWithValue("id", id);
            await clear.ExecuteNonQueryAsync(ct);
        }
        await SaveTechnologiesAsync(conn, tx, id, request.Technologies, ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteProfileAsync(Guid id, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            DELETE FROM test_profile p WHERE p.id=@id
            AND NOT EXISTS(SELECT 1 FROM interview i WHERE i.profile_id=p.id)
            RETURNING p.id
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        if (await cmd.ExecuteScalarAsync(ct) is not null) return Results.NoContent();
        await using var exists = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM test_profile WHERE id=@id)", conn);
        exists.Parameters.AddWithValue("id", id);
        return (bool)(await exists.ExecuteScalarAsync(ct))!
            ? Results.Problem(statusCode: 409, title: "Profile is in use", detail: "A profile with interview history cannot be deleted.")
            : Results.NotFound();
    }

    private static async Task<IResult> GetCompetenciesAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var items = new List<object>();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT id,code,name,is_critical FROM competency ORDER BY name", conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) items.Add(new { id = reader.GetGuid(0), code = reader.GetString(1), name = reader.GetString(2), isCritical = reader.GetBoolean(3) });
        return Results.Ok(items);
    }

    private static async Task<IResult> CreateCompetencyAsync(AdminCompetencyRequest request, NpgsqlDataSource db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 80 || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 200)
            return Invalid("A competency code (max 80) and name (max 200) are required.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("INSERT INTO competency(code,name,is_critical) VALUES(@code,@name,@critical) RETURNING id", conn);
        cmd.Parameters.AddWithValue("code", request.Code.Trim().ToLowerInvariant());
        cmd.Parameters.AddWithValue("name", request.Name.Trim());
        cmd.Parameters.AddWithValue("critical", request.IsCritical);
        try { return Results.Created("/api/v1/admin/competencies", new { id = await cmd.ExecuteScalarAsync(ct) }); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        { return Results.Problem(statusCode: 409, title: "Competency already exists"); }
    }

    private static async Task<IResult> GetCriteriaAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var items = new List<object>();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT c.id,c.competency_id,co.name,c.level,c.dimension,v.version,v.statement,v.weight,v.is_critical,
                   v.fallback_question,v.status,v.review_status,v.id,
                   COALESCE((SELECT jsonb_agg(cr.role_key ORDER BY cr.role_key) FROM criterion_role cr WHERE cr.criterion_id=c.id),'[]'::jsonb)::text,
                   COALESCE((SELECT jsonb_agg(t.name ORDER BY t.name) FROM criterion_technology ct JOIN technology t ON t.id=ct.technology_id WHERE ct.criterion_id=c.id),'[]'::jsonb)::text
            FROM criterion c JOIN competency co ON co.id=c.competency_id
            LEFT JOIN LATERAL(SELECT * FROM criterion_version WHERE criterion_id=c.id ORDER BY version DESC LIMIT 1) v ON true
            ORDER BY co.name,c.level,c.dimension
            """, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            items.Add(new { id = reader.GetGuid(0), competencyId = reader.GetGuid(1), competency = reader.GetString(2), level = reader.GetString(3), dimension = reader.GetString(4), version = reader.IsDBNull(5) ? (int?)null : reader.GetInt32(5), statement = reader.IsDBNull(6) ? null : reader.GetString(6), weight = reader.IsDBNull(7) ? (decimal?)null : reader.GetDecimal(7), isCritical = !reader.IsDBNull(8) && reader.GetBoolean(8), fallbackQuestion = reader.IsDBNull(9) ? null : reader.GetString(9), status = reader.IsDBNull(10) ? null : reader.GetString(10), reviewStatus = reader.IsDBNull(11) ? null : reader.GetString(11), versionId = reader.IsDBNull(12) ? (Guid?)null : reader.GetGuid(12), roles = JsonSerializer.Deserialize<string[]>(reader.GetString(13)) ?? [], technologies = JsonSerializer.Deserialize<string[]>(reader.GetString(14)) ?? [] });
        return Results.Ok(items);
    }

    private static async Task<IResult> CreateCriterionAsync(AdminCriterionRequest request, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!ValidCriterion(request)) return Invalid("Criterion requires a valid level, dimension, statement, positive weight, and competency.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = Guid.NewGuid();
        await using (var cmd = new NpgsqlCommand("INSERT INTO criterion(id,competency_id,level,dimension) VALUES(@id,@competency,@level,@dimension)", conn, tx))
        {
            cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("competency", request.CompetencyId);
            cmd.Parameters.AddWithValue("level", request.Level); cmd.Parameters.AddWithValue("dimension", request.Dimension);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await InsertVersionAsync(conn, tx, id, 1, request, ct);
        await SaveCriterionTagsAsync(conn, tx, id, request, ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/admin/criteria/{id}", new { id, version = 1, status = "draft" });
    }

    private static async Task<IResult> AddCriterionVersionAsync(Guid id, AdminCriterionRequest request, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!ValidCriterion(request)) return Invalid("Criterion requires a valid level, dimension, statement, positive weight, and competency.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using var lockCriterion = new NpgsqlCommand("SELECT id FROM criterion WHERE id=@id FOR UPDATE", conn, tx);
        lockCriterion.Parameters.AddWithValue("id", id);
        if (await lockCriterion.ExecuteScalarAsync(ct) is null) return Results.NotFound();
        int version;
        await using (var next = new NpgsqlCommand("SELECT COALESCE(max(version),0)+1 FROM criterion_version WHERE criterion_id=@id", conn, tx))
        { next.Parameters.AddWithValue("id", id); version = (int)(await next.ExecuteScalarAsync(ct))!; }
        await InsertVersionAsync(conn, tx, id, version, request, ct);
        await SaveCriterionTagsAsync(conn, tx, id, request, ct);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/v1/admin/criteria/{id}/versions/{version}", new { id, version, status = "draft" });
    }

    private static async Task<IResult> ReviewCriterionAsync(Guid id, AdminReviewRequest request, HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        var approve = string.Equals(request.Verdict, "approve", StringComparison.OrdinalIgnoreCase);
        if (!approve && !string.Equals(request.Verdict, "request_changes", StringComparison.OrdinalIgnoreCase)) return Invalid("Verdict must be approve or request_changes.");
        if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession session) return Unauthorized();

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        Guid versionId; string level; bool critical;
        await using (var find = new NpgsqlCommand("""
            SELECT v.id,c.level,v.is_critical FROM criterion c
            JOIN LATERAL(SELECT * FROM criterion_version WHERE criterion_id=c.id ORDER BY version DESC LIMIT 1) v ON true
            WHERE c.id=@id FOR UPDATE OF c
            """, conn, tx))
        {
            find.Parameters.AddWithValue("id", id);
            await using var reader = await find.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.NotFound();
            versionId = reader.GetGuid(0); level = reader.GetString(1); critical = reader.GetBoolean(2);
        }
        var expertReview = critical || level == "Senior";
        if (approve && expertReview && !session.Roles.Contains("expert_reviewer"))
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Expert review required", detail: "Critical and Senior criteria require an expert_reviewer account.");

        var status = approve ? "approved" : "disputed";
        var reviewStatus = approve ? expertReview ? "expert_reviewed" : "internally_reviewed" : "unreviewed";
        await using (var duplicate = new NpgsqlCommand("SELECT 1 FROM criterion_review WHERE criterion_version_id=@version AND reviewer_user_id=@user", conn, tx))
        {
            duplicate.Parameters.AddWithValue("version", versionId); duplicate.Parameters.AddWithValue("user", session.UserId);
            if (await duplicate.ExecuteScalarAsync(ct) is not null)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Review already submitted", detail: "Each account may review a criterion version only once.");
        }
        await using (var saveReview = new NpgsqlCommand("INSERT INTO criterion_review(criterion_version_id,reviewer_user_id,reviewer,verdict,comment) VALUES(@version,@user,@reviewer,@verdict,@comment)", conn, tx))
        {
            saveReview.Parameters.AddWithValue("version", versionId); saveReview.Parameters.AddWithValue("user", session.UserId);
            saveReview.Parameters.AddWithValue("reviewer", session.DisplayName); saveReview.Parameters.AddWithValue("verdict", status);
            saveReview.Parameters.AddWithValue("comment", (object?)request.Comment ?? DBNull.Value);
            await saveReview.ExecuteNonQueryAsync(ct);
        }
        if (approve && expertReview)
        {
            await using var count = new NpgsqlCommand("""
                SELECT count(DISTINCT cr.reviewer_user_id)::int
                FROM criterion_review cr
                JOIN app_user_role ur ON ur.user_id=cr.reviewer_user_id
                JOIN app_role role ON role.id=ur.role_id AND role.code='expert_reviewer'
                WHERE cr.criterion_version_id=@version AND cr.verdict='approved'
                """, conn, tx);
            count.Parameters.AddWithValue("version", versionId);
            var expertVotes = (int)(await count.ExecuteScalarAsync(ct))!;
            if (expertVotes < 2)
            {
                await using var pending = new NpgsqlCommand("UPDATE criterion_version SET status='review',review_status='expert_reviewed' WHERE id=@id", conn, tx);
                pending.Parameters.AddWithValue("id", versionId); await pending.ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { id, versionId, status = "review", reviewStatus = "expert_reviewed", expertVotesRequired = 2, expertVotesReceived = expertVotes });
            }
        }
        await using (var update = new NpgsqlCommand("UPDATE criterion_version SET status=@status,review_status=@review WHERE id=@id", conn, tx))
        {
            update.Parameters.AddWithValue("status", status); update.Parameters.AddWithValue("review", reviewStatus); update.Parameters.AddWithValue("id", versionId);
            await update.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new { id, versionId, status, reviewStatus, expertVotesRequired = expertReview && approve ? 2 : 1 });
    }

    private static async Task<IResult> GetUsersAsync(HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!IsAdmin(context)) return Forbidden();
        var items = new List<object>();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT u.id,u.email,u.display_name,u.is_active,u.created_at,COALESCE(array_agg(r.code ORDER BY r.code) FILTER(WHERE r.code IS NOT NULL),'{}')
            FROM app_user u LEFT JOIN app_user_role ur ON ur.user_id=u.id LEFT JOIN app_role r ON r.id=ur.role_id
            GROUP BY u.id ORDER BY u.created_at DESC
            """, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) items.Add(new { id = reader.GetGuid(0), email = reader.GetString(1), displayName = reader.GetString(2), isActive = reader.GetBoolean(3), createdAt = reader.GetFieldValue<DateTimeOffset>(4), roles = reader.GetFieldValue<string[]>(5) });
        return Results.Ok(items);
    }

    private static async Task<IResult> GetUserStatsAsync(Guid id, HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!IsAdmin(context)) return Forbidden();
        await using var conn = await db.OpenConnectionAsync(ct);
        string email, displayName;
        int total, completed, active, failed, monthlyUsed;
        string? planCode, planName;
        int? monthlyLimit;
        await using (var summary = new NpgsqlCommand("""
            SELECT u.email,u.display_name,
              (SELECT count(*)::int FROM interview i WHERE i.owner_user_id=u.id),
              (SELECT count(*)::int FROM interview i WHERE i.owner_user_id=u.id AND i.status='completed'),
              (SELECT count(*)::int FROM interview i WHERE i.owner_user_id=u.id AND i.status IN ('active','finishing')),
              (SELECT count(*)::int FROM interview i WHERE i.owner_user_id=u.id AND i.status='failed'),
              (SELECT p.code FROM user_subscription s JOIN subscription_plan p ON p.id=s.plan_id WHERE s.user_id=u.id AND p.is_active),
              (SELECT p.name FROM user_subscription s JOIN subscription_plan p ON p.id=s.plan_id WHERE s.user_id=u.id AND p.is_active),
              (SELECT p.monthly_interview_limit FROM user_subscription s JOIN subscription_plan p ON p.id=s.plan_id WHERE s.user_id=u.id AND p.is_active),
              COALESCE((SELECT usage.interviews_started FROM subscription_usage usage
                WHERE usage.user_id=u.id AND usage.period_start=date_trunc('month',CURRENT_DATE)::date),0)
            FROM app_user u WHERE u.id=@id
            """, conn))
        {
            summary.Parameters.AddWithValue("id", id);
            await using var reader = await summary.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.NotFound();
            email = reader.GetString(0); displayName = reader.GetString(1);
            total = reader.GetInt32(2); completed = reader.GetInt32(3);
            active = reader.GetInt32(4); failed = reader.GetInt32(5);
            planCode = reader.IsDBNull(6) ? null : reader.GetString(6);
            planName = reader.IsDBNull(7) ? null : reader.GetString(7);
            monthlyLimit = reader.IsDBNull(8) ? null : reader.GetInt32(8);
            monthlyUsed = reader.GetInt32(9);
        }

        var interviews = new List<object>();
        await using (var history = new NpgsqlCommand("""
            SELECT i.id,
              COALESCE(i.profile_snapshot->>'role',p.role),
              COALESCE(i.profile_snapshot->>'targetLevel',i.config_snapshot->>'target_level',p.target_level),
              COALESCE(i.profile_snapshot->>'mode',i.config_snapshot->>'mode','quick'),
              COALESCE(i.profile_snapshot->>'interviewLanguage',i.config_snapshot->>'interview_language','ru'),
              i.status,i.finish_reason,i.created_at,i.completed_at,
              (SELECT r.narrative_status FROM interview_report r WHERE r.interview_id=i.id ORDER BY r.report_version DESC LIMIT 1)
            FROM interview i LEFT JOIN test_profile p ON p.id=i.profile_id
            WHERE i.owner_user_id=@id ORDER BY i.created_at DESC LIMIT 30
            """, conn))
        {
            history.Parameters.AddWithValue("id", id);
            await using var reader = await history.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) interviews.Add(new
            {
                id = reader.GetGuid(0), role = reader.IsDBNull(1) ? null : reader.GetString(1),
                targetLevel = reader.IsDBNull(2) ? null : reader.GetString(2),
                mode = reader.GetString(3), language = reader.GetString(4), status = reader.GetString(5),
                finishReason = reader.IsDBNull(6) ? null : reader.GetString(6),
                createdAt = reader.GetFieldValue<DateTimeOffset>(7),
                completedAt = reader.IsDBNull(8) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(8),
                reportStatus = reader.IsDBNull(9) ? null : reader.GetString(9)
            });
        }
        return Results.Ok(new
        {
            user = new { id, email, displayName },
            interviews = new { total, completed, active, failed },
            subscription = new { planCode, planName, monthlyLimit, monthlyUsed },
            recentInterviews = interviews
        });
    }

    private static async Task<IResult> GetModerationQueueAsync(HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession session ||
            !session.Roles.Contains("admin") && !session.Roles.Contains("expert_reviewer")) return Forbidden();
        var items = new List<object>();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT i.id,i.created_at,COALESCE(i.profile_snapshot->>'role',p.role),
              COALESCE(i.profile_snapshot->>'targetLevel',i.config_snapshot->>'target_level',p.target_level),
              COALESCE(i.profile_snapshot->>'technologies','[]'),u.display_name,
              COALESCE((SELECT jsonb_agg(jsonb_build_object('seq',t.seq,'question',t.question_text,'answer',a.text) ORDER BY t.seq)
                FROM turn t LEFT JOIN answer a ON a.turn_id=t.id WHERE t.interview_id=i.id),'[]')::text,
              m.verdict,m.comment
            FROM interview i LEFT JOIN test_profile p ON p.id=i.profile_id
            LEFT JOIN app_user u ON u.id=i.owner_user_id
            LEFT JOIN interview_moderation m ON m.interview_id=i.id
            WHERE i.status='completed' ORDER BY (m.interview_id IS NULL) DESC,i.created_at DESC LIMIT 100
            """, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) items.Add(new
        {
            id=reader.GetGuid(0),createdAt=reader.GetFieldValue<DateTimeOffset>(1),role=reader.IsDBNull(2)?null:reader.GetString(2),
            targetLevel=reader.IsDBNull(3)?null:reader.GetString(3),technologies=reader.GetString(4),
            candidate=reader.IsDBNull(5)?"Гость":reader.GetString(5),turns=JsonSerializer.Deserialize<object[]>(reader.GetString(6)),
            verdict=reader.IsDBNull(7)?null:reader.GetString(7),comment=reader.IsDBNull(8)?null:reader.GetString(8)
        });
        return Results.Ok(items);
    }

    private static async Task<IResult> ModerateInterviewAsync(Guid id, AdminReviewRequest request, HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession user ||
            !user.Roles.Contains("admin") && !user.Roles.Contains("expert_reviewer")) return Forbidden();
        var verdict = request.Verdict.ToLowerInvariant() switch { "approve" => "approved", "request_changes" => "flagged", _ => null };
        var comment = request.Comment?.Trim() ?? "";
        if (verdict is null || comment.Length > 2000) return Invalid("Choose approve or request_changes and keep the comment under 2,000 characters.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO interview_moderation(interview_id,moderator_user_id,verdict,comment)
            SELECT id,@user,@verdict,@comment FROM interview WHERE id=@id AND status='completed'
            ON CONFLICT(interview_id) DO UPDATE SET moderator_user_id=EXCLUDED.moderator_user_id,
              verdict=EXCLUDED.verdict,comment=EXCLUDED.comment,created_at=now()
            RETURNING interview_id
            """, conn);
        cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("user", user.UserId);
        cmd.Parameters.AddWithValue("verdict", verdict); cmd.Parameters.AddWithValue("comment", comment);
        return await cmd.ExecuteScalarAsync(ct) is null ? Results.NotFound() : Results.Ok(new { id, verdict });
    }

    private static async Task<IResult> CreateUserAsync(AdminUserRequest request, HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!IsAdmin(context)) return Forbidden();
        if (string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 320 || !request.Email.Contains('@') ||
            string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Length > 200 ||
            string.IsNullOrEmpty(request.Password) || request.Password.Length < 12 || request.Password.Length > 1024 ||
            request.Roles.Length == 0 || request.Roles.Any(role => role is not ("admin" or "catalog_editor" or "expert_reviewer")))
            return Invalid("Provide a valid email, display name, password of at least 12 characters, and known roles.");
        var normalized = AdminAuth.NormalizeEmail(request.Email);
        var userId = Guid.NewGuid();
        var user = new AdminUser(userId, request.Email.Trim(), request.DisplayName.Trim(), string.Empty);
        var hash = new Microsoft.AspNetCore.Identity.PasswordHasher<AdminUser>().HashPassword(user, request.Password);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using (var create = new NpgsqlCommand("INSERT INTO app_user(id,email,normalized_email,display_name,password_hash) VALUES(@id,@email,@normalized,@name,@hash)", conn, tx))
            {
                create.Parameters.AddWithValue("id", userId); create.Parameters.AddWithValue("email", request.Email.Trim());
                create.Parameters.AddWithValue("normalized", normalized); create.Parameters.AddWithValue("name", request.DisplayName.Trim()); create.Parameters.AddWithValue("hash", hash);
                await create.ExecuteNonQueryAsync(ct);
            }
            foreach (var role in request.Roles.Distinct(StringComparer.Ordinal))
            {
                await using var grant = new NpgsqlCommand("INSERT INTO app_user_role(user_id,role_id) SELECT @user,(SELECT id FROM app_role WHERE code=@role)", conn, tx);
                grant.Parameters.AddWithValue("user", userId); grant.Parameters.AddWithValue("role", role);
                await grant.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        { await tx.RollbackAsync(ct); return Results.Problem(statusCode: 409, title: "Account already exists"); }
        return Results.Created($"/api/v1/admin/users/{userId}", new { id = userId, email = request.Email.Trim(), roles = request.Roles.Distinct() });
    }

    private static async Task InsertVersionAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, int number, AdminCriterionRequest request, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO criterion_version(criterion_id,version,statement,weight,is_critical,typical_errors,fallback_question,status,review_status)
            VALUES(@id,@version,@statement,@weight,@critical,'[]'::jsonb,@fallback,'draft','unreviewed')
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("version", number); cmd.Parameters.AddWithValue("statement", request.Statement.Trim());
        cmd.Parameters.AddWithValue("weight", request.Weight); cmd.Parameters.AddWithValue("critical", request.IsCritical);
        cmd.Parameters.AddWithValue("fallback", (object?)request.FallbackQuestion ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task SaveCriterionTagsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid criterionId, AdminCriterionRequest request, CancellationToken ct)
    {
        foreach (var role in request.Roles.Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct())
        {
            await using var cmd = new NpgsqlCommand("INSERT INTO criterion_role(criterion_id,role_key) VALUES(@id,@role) ON CONFLICT DO NOTHING", conn, tx);
            cmd.Parameters.AddWithValue("id", criterionId); cmd.Parameters.AddWithValue("role", role); await cmd.ExecuteNonQueryAsync(ct);
        }
        foreach (var technology in request.Technologies.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Guid techId;
            await using (var get = new NpgsqlCommand("INSERT INTO technology(name) VALUES(@name) ON CONFLICT(name) DO UPDATE SET name=EXCLUDED.name RETURNING id", conn, tx))
            { get.Parameters.AddWithValue("name", technology); techId = (Guid)(await get.ExecuteScalarAsync(ct))!; }
            await using var link = new NpgsqlCommand("INSERT INTO criterion_technology(criterion_id,technology_id) VALUES(@criterion,@technology) ON CONFLICT DO NOTHING", conn, tx);
            link.Parameters.AddWithValue("criterion", criterionId); link.Parameters.AddWithValue("technology", techId); await link.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task SaveTechnologiesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid profileId, IEnumerable<string> technologies, CancellationToken ct)
    {
        foreach (var technology in technologies.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            await using var get = new NpgsqlCommand("INSERT INTO technology(name) VALUES(@name) ON CONFLICT(name) DO UPDATE SET name=EXCLUDED.name RETURNING id", conn, tx);
            get.Parameters.AddWithValue("name", technology);
            var id = (Guid)(await get.ExecuteScalarAsync(ct))!;
            await using var link = new NpgsqlCommand("INSERT INTO profile_technology(profile_id,technology_id) VALUES(@profile,@technology) ON CONFLICT DO NOTHING", conn, tx);
            link.Parameters.AddWithValue("profile", profileId); link.Parameters.AddWithValue("technology", id); await link.ExecuteNonQueryAsync(ct);
        }
    }

    private static void AddProfileParameters(NpgsqlCommand cmd, AdminProfileRequest request)
    {
        cmd.Parameters.AddWithValue("name", request.Name.Trim()); cmd.Parameters.AddWithValue("role", request.Role.Trim()); cmd.Parameters.AddWithValue("level", request.TargetLevel);
    }

    private static bool ValidProfile(AdminProfileRequest r) => !string.IsNullOrWhiteSpace(r.Name) && r.Name.Length <= 200 &&
        !string.IsNullOrWhiteSpace(r.Role) && r.Role.Length <= 200 && r.TargetLevel is "Junior" or "Middle" or "Senior" &&
        r.Technologies is { Length: > 0 and <= 30 } && r.Technologies.All(t => !string.IsNullOrWhiteSpace(t) && t.Length <= 120);

    private static bool ValidCriterion(AdminCriterionRequest r) => r.CompetencyId != Guid.Empty && r.Level is "Junior" or "Middle" or "Senior" &&
        r.Dimension is "K" or "P" or "E" or "A" && !string.IsNullOrWhiteSpace(r.Statement) && r.Statement.Length <= 4000 &&
        r.Weight > 0 && r.Weight <= 100 && (r.FallbackQuestion?.Length ?? 0) <= 4000 && r.Roles.Length <= 30 && r.Technologies.Length <= 30;

    private static bool IsAdmin(HttpContext context) => context.Items[AdminAuthFilter.SessionKey] is AdminSession session && session.Roles.Contains("admin");
    private static IResult Invalid(string detail) => Results.Problem(statusCode: 400, title: "Invalid request", detail: detail);
    private static IResult Unauthorized() => Results.Problem(statusCode: 401, title: "Unauthorized", detail: "A valid admin session is required.");
    private static IResult Forbidden() => Results.Problem(statusCode: 403, title: "Forbidden", detail: "Administrator privileges are required.");
}
