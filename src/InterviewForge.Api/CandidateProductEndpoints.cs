using Npgsql;

public sealed record ActivatePlanRequest(string PlanCode);

public static class CandidateProductEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/subscription/plans", GetPlansAsync);
        var candidate = api.MapGroup("").AddEndpointFilter<CandidateAuthFilter>();
        candidate.MapGet("/subscription/me", GetSubscriptionAsync);
        candidate.MapPost("/subscription/activate", ActivatePlanAsync);
    }

    private static async Task<IResult> GetPlansAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var plans = new List<object>();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT code,name,monthly_interview_limit,max_turns,allowed_modes,price_rub
            FROM subscription_plan WHERE is_active ORDER BY price_rub,code
            """, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            plans.Add(new
            {
                code = reader.GetString(0), name = reader.GetString(1),
                monthlyInterviewLimit = reader.GetInt32(2), maxTurns = reader.GetInt32(3),
                allowedModes = reader.GetFieldValue<string[]>(4), priceRub = reader.GetInt32(5),
                activationIsDemo = true
            });
        return Results.Ok(plans);
    }

    private static async Task<IResult> GetSubscriptionAsync(HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession user)
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT p.code,p.name,p.monthly_interview_limit,p.max_turns,p.allowed_modes,p.price_rub,s.started_at,s.activation_mode,
              COALESCE((SELECT u.interviews_started FROM subscription_usage u WHERE u.user_id=s.user_id
                AND u.period_start=date_trunc('month',timezone('UTC',now()))::date),0)
            FROM user_subscription s JOIN subscription_plan p ON p.id=s.plan_id
            WHERE s.user_id=@user AND p.is_active
            """, conn);
        cmd.Parameters.AddWithValue("user", user.UserId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Subscription not found");
        var used = reader.GetInt32(8);
        var limit = reader.GetInt32(2);
        return Results.Ok(new
        {
            planCode = reader.GetString(0), planName = reader.GetString(1), monthlyInterviewLimit = limit,
            interviewsUsed = used, interviewsRemaining = Math.Max(0, limit - used), maxTurns = reader.GetInt32(3),
            allowedModes = reader.GetFieldValue<string[]>(4), priceRub = reader.GetInt32(5),
            startedAt = reader.GetFieldValue<DateTimeOffset>(6), activationMode = reader.GetString(7)
        });
    }

    private static async Task<IResult> ActivatePlanAsync(ActivatePlanRequest request, HttpContext context,
        NpgsqlDataSource db, CancellationToken ct)
    {
        if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession user)
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized);
        var code = request.PlanCode?.Trim().ToLowerInvariant();
        if (code is not ("free" or "plus"))
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown plan");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO user_subscription(user_id,plan_id,started_at,updated_at,activation_mode)
            SELECT @user,id,now(),now(),'coursework_demo' FROM subscription_plan WHERE code=@code AND is_active
            ON CONFLICT(user_id) DO UPDATE SET plan_id=EXCLUDED.plan_id,started_at=now(),updated_at=now(),activation_mode='coursework_demo'
            RETURNING user_id
            """, conn);
        cmd.Parameters.AddWithValue("user", user.UserId);
        cmd.Parameters.AddWithValue("code", code);
        if (await cmd.ExecuteScalarAsync(ct) is null) return Results.NotFound();
        return Results.Ok(new { planCode = code, activationMode = "coursework_demo", paymentIntegrated = false });
    }
}
