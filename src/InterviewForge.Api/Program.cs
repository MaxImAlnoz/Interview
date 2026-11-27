using InterviewForge.Application.Ai;
using InterviewForge.Infrastructure.Ai;
using InterviewForge.Infrastructure.Interviews;
using InterviewForge.Infrastructure.Persistence;
using InterviewForge.Infrastructure.Queue;
using InterviewForge.Infrastructure.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Cryptography;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

var llmSection = builder.Configuration.GetSection("InterviewForge:Llm");
var interviewSection = builder.Configuration.GetSection("InterviewForge:Interview");
var jobsSection = builder.Configuration.GetSection("InterviewForge:Jobs");
var scoringSection = builder.Configuration.GetSection("InterviewForge:Scoring");
var maxTurns = interviewSection.GetValue("MaxTurns", 12);
var maxFollowups = interviewSection.GetValue("MaxFollowUpsPerCriterion", 2);
var reserveTurns = interviewSection.GetValue("ReserveTurns", 2);
var finalizeDeadlineMinutes = interviewSection.GetValue("FinalizeDeadlineMinutes", 15);
var generateAttempts = jobsSection.GetValue("GenerateTurnMaxAttempts", 5);
var routeAttempts = jobsSection.GetValue("RouteAnswerMaxAttempts", 3);
var evaluateAttempts = jobsSection.GetValue("EvaluateAnswerMaxAttempts", 5);
var finalizeAttempts = jobsSection.GetValue("FinalizeMaxAttempts", 5);
var buildReportAttempts = jobsSection.GetValue("BuildReportMaxAttempts", 3);
var finalizeRecoveryCycles = jobsSection.GetValue("FinalizeMaxRecoveryCycles", 3);
var minMeaningfulAnswers = interviewSection.GetValue("MinMeaningfulAnswersForLevelVerdict", 3);
var minCriteriaForCritical = scoringSection.GetValue("MinCriteriaForCriticalCompetency", 2);
var llmProvider = llmSection["Provider"] ?? "gemini";
var defaultLlmEndpoint = llmProvider.Equals("groq", StringComparison.OrdinalIgnoreCase)
    ? "https://api.groq.com/openai/v1/chat/completions"
    : "https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
var llmApiKey = llmProvider.Equals("groq", StringComparison.OrdinalIgnoreCase)
    ? builder.Configuration["Groq:ApiKey"] ?? builder.Configuration["GROQ_API_KEY"] ?? llmSection["ApiKey"] ?? string.Empty
    : builder.Configuration["Gemini:ApiKey"] ?? llmSection["ApiKey"] ?? string.Empty;
var llmOptions = new LlmOptions(
    llmSection["Endpoint"] ?? defaultLlmEndpoint,
    llmApiKey,
    llmSection["Model"] ?? string.Empty,
    llmProvider,
    llmSection["PromptVersion"] ?? "if-v1",
    llmSection.GetValue("TimeoutSeconds", 120),
    llmSection.GetValue("Temperature", 0.1),
    llmSection.GetValue("MaxOutputTokens", 4096));
var scoringParams = new InterviewForge.Domain.Rules.ScoringParams(
    scoringSection.GetValue("PenaltyMajor", 0.15), scoringSection.GetValue("PenaltyMinor", 0.05),
    scoringSection.GetValue("PenaltyCap", 0.30), scoringSection.GetValue("KBase", 1.0),
    scoringSection.GetValue("NCap", 3.0), scoringSection.GetValue("HalfLifeDays", 90.0),
    scoringSection.GetValue("PriorAlpha", 1.0), scoringSection.GetValue("PriorBeta", 1.0),
    scoringSection.GetValue("LevelConfirmLowerBound", 0.65), scoringSection.GetValue("LevelConfirmIntervalPercent", 80.0));
var courseworkDemoMode = builder.Configuration.GetValue<bool>("InterviewForge:DemoMode");
var courseworkRoleAccounts = builder.Configuration.GetValue<bool>("InterviewForge:DemoRoleAccounts");
if (courseworkDemoMode && !builder.Environment.IsDevelopment())
    throw new InvalidOperationException("InterviewForge:DemoMode is only allowed in Development.");
if (courseworkRoleAccounts && !builder.Environment.IsDevelopment())
    throw new InvalidOperationException("InterviewForge:DemoRoleAccounts is only allowed in Development.");
builder.Services.AddSingleton(llmOptions);
builder.Services.AddSingleton(sp => Npgsql.NpgsqlDataSource.Create(builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default is required")));
builder.Services.AddDbContext<InterviewForgeDbContext>(options => options.UseNpgsql(builder.Configuration.GetConnectionString("Default")));
if (llmProvider.Equals("gemini", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHttpClient<GeminiLlmClient>(client => client.Timeout = TimeSpan.FromSeconds(llmOptions.TimeoutSeconds));
    builder.Services.AddSingleton<ILlmClient>(sp => new AuditedLlmClient(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
        sp.GetRequiredService<GeminiLlmClient>(), llmOptions));
}
else if (llmProvider.Equals("groq", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHttpClient<OpenAiCompatibleLlmClient>(client => client.Timeout = TimeSpan.FromSeconds(llmOptions.TimeoutSeconds));
    builder.Services.AddSingleton<ILlmClient>(sp => new AuditedLlmClient(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
        sp.GetRequiredService<OpenAiCompatibleLlmClient>(), llmOptions));
}
else
{
    throw new InvalidOperationException($"Unsupported InterviewForge:Llm:Provider '{llmProvider}'. Supported providers: gemini, groq.");
}
if (courseworkDemoMode)
{
    builder.Services.AddSingleton<CourseworkDemoAiProviders>();
    builder.Services.AddSingleton<IInterviewProvider>(sp => sp.GetRequiredService<CourseworkDemoAiProviders>());
    builder.Services.AddSingleton<IEvaluationProvider>(sp => sp.GetRequiredService<CourseworkDemoAiProviders>());
    builder.Services.AddSingleton<IReportProvider>(sp => sp.GetRequiredService<CourseworkDemoAiProviders>());
}
else
{
    builder.Services.AddSingleton<IInterviewProvider, LlmInterviewProvider>();
    builder.Services.AddSingleton<IEvaluationProvider>(sp => new LlmEvaluationProvider(sp.GetRequiredService<ILlmClient>(), llmOptions.PromptVersion));
    builder.Services.AddSingleton<IReportProvider, LlmReportProvider>();
}
builder.Services.AddSingleton<InterviewService>();
builder.Services.AddSingleton<EmailCodeService>();
builder.Services.AddSingleton<ReportService>();
builder.Services.AddScoped<InterviewAccessFilter>();
builder.Services.AddScoped<AdminAuthFilter>();
builder.Services.AddScoped<CandidateAuthFilter>();
builder.Services.AddRateLimiter(options => options.AddPolicy("admin-login", context =>
    RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        })));
builder.Services.AddOptions<RateLimiterOptions>();
builder.Services.Configure<RateLimiterOptions>(options =>
{
    options.AddPolicy("interview-create", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("interview-answer", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("candidate-register", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromHours(1), QueueLimit = 0, AutoReplenishment = true }));
});
builder.Services.AddSingleton(new WorkerOptions(finalizeDeadlineMinutes, finalizeAttempts, generateAttempts,
    buildReportAttempts, finalizeRecoveryCycles, minMeaningfulAnswers, minCriteriaForCritical,
    scoringSection["CalculationVersion"] ?? "v1"));
var workerId = $"api-{Environment.MachineName}-{Guid.NewGuid():N}";
builder.Services.AddSingleton<IJobQueue>(sp => new JobQueue(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), workerId));
builder.Services.AddSingleton(sp => WorkerLoopOptions.FromSeconds(
    llmOptions.TimeoutSeconds, jobsSection.GetValue("LeaseMultiplierOfAiTimeout", 2.5), jobsSection.GetValue("HeartbeatSeconds", 20),
    jobsSection.GetValue("PollIntervalMilliseconds", 500)));
builder.Services.AddSingleton(sp => new WorkerLoop(sp.GetRequiredService<IJobQueue>(),
    [sp.GetRequiredService<GenerateTurnHandler>(), sp.GetRequiredService<RouteAnswerHandler>(), sp.GetRequiredService<EvaluateAnswerHandler>(),
     sp.GetRequiredService<FinalizeInterviewHandler>(), sp.GetRequiredService<BuildReportHandler>()], sp.GetRequiredService<WorkerLoopOptions>()));
builder.Services.AddSingleton(scoringParams);
builder.Services.AddSingleton(new ReconcilerOptions(
    TimeSpan.FromMilliseconds(jobsSection.GetValue("ReconcilerPollIntervalMilliseconds", 30000)),
    TimeSpan.FromHours(interviewSection.GetValue("IdleTimeoutHours", 24)), generateAttempts, routeAttempts,
    finalizeAttempts, finalizeRecoveryCycles, buildReportAttempts, finalizeDeadlineMinutes));
builder.Services.AddSingleton(sp => new GenerateTurnHandler(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
    sp.GetRequiredService<IInterviewProvider>(), sp.GetRequiredService<InterviewService>(), sp.GetRequiredService<WorkerOptions>(), workerId));
builder.Services.AddSingleton(sp => new RouteAnswerHandler(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
    sp.GetRequiredService<IInterviewProvider>(), sp.GetRequiredService<InterviewService>(), sp.GetRequiredService<WorkerOptions>(), workerId));
builder.Services.AddSingleton(sp => new EvaluateAnswerHandler(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
    sp.GetRequiredService<IEvaluationProvider>(), workerId));
builder.Services.AddSingleton(sp => new FinalizeInterviewHandler(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
    sp.GetRequiredService<InterviewForge.Domain.Rules.ScoringParams>(), sp.GetRequiredService<WorkerOptions>(), workerId));
builder.Services.AddSingleton(sp => new BuildReportHandler(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
    sp.GetRequiredService<IReportProvider>(), workerId));
builder.Services.AddSingleton<Reconciler>();
builder.Services.AddHostedService<WorkerHostedService>();

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();
if (courseworkDemoMode)
    app.Logger.LogWarning("COURSEWORK DEMO MODE IS ENABLED: AI routing and scores use deterministic heuristics, not Gemini.");

await using (var scope = app.Services.CreateAsyncScope())
{
    var context = scope.ServiceProvider.GetRequiredService<InterviewForgeDbContext>();
    try
    {
        await context.Database.MigrateAsync();
        await DemoSeed.ApplyAsync(scope.ServiceProvider.GetRequiredService<Npgsql.NpgsqlDataSource>());
        await AdminAuth.EnsureBootstrapAdminAsync(
            scope.ServiceProvider.GetRequiredService<Npgsql.NpgsqlDataSource>(),
            builder.Configuration,
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("AdminBootstrap"),
            CancellationToken.None);
        if (builder.Environment.IsDevelopment())
        {
            await CourseworkDemoSeed.ApplyAsync(scope.ServiceProvider.GetRequiredService<Npgsql.NpgsqlDataSource>());
            if (courseworkRoleAccounts)
                await AdminAuth.EnsureCourseworkRoleAccountsAsync(
                    scope.ServiceProvider.GetRequiredService<Npgsql.NpgsqlDataSource>(),
                    scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("CourseworkRoleAccounts"),
                    CancellationToken.None);
        }
    }
    catch (Npgsql.PostgresException ex) when (ex.SqlState is "28P01" or "28000" or "3D000")
    {
        throw new InvalidOperationException(
            $"Cannot connect to PostgreSQL as configured (SQLSTATE {ex.SqlState}). Create the local interviewforge role/database or override ConnectionStrings:Default; see README.md.", ex);
    }
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

if (!app.Environment.IsDevelopment()) app.UseHttpsRedirection();
app.UseExceptionHandler(handler => handler.Run(async context =>
{
    var error = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    var (status, title) = error switch
    {
        ConflictException => (StatusCodes.Status409Conflict, "Conflict"),
        SubscriptionLimitException => (StatusCodes.Status429TooManyRequests, "Subscription limit reached"),
        KeyNotFoundException => (StatusCodes.Status404NotFound, "Not Found"),
        ArgumentException => (StatusCodes.Status400BadRequest, "Invalid Request"),
        _ => (StatusCodes.Status500InternalServerError, "Internal Server Error")
    };
    context.Response.StatusCode = status;
    await Results.Problem(statusCode: status, title: title, detail: status < 500 ? error?.Message : null).ExecuteAsync(context);
}));
app.UseRateLimiter();

var api = app.MapGroup("/api/v1");
api.MapPost("/auth/login", AdminAuth.LoginAsync).RequireRateLimiting("admin-login");
api.MapPost("/auth/register", AdminAuth.RegisterCandidateAsync).RequireRateLimiting("candidate-register");
api.MapPost("/auth/verify-email", EmailAuthEndpoints.VerifyAsync).RequireRateLimiting("candidate-register");
api.MapPost("/auth/resend-verification", EmailAuthEndpoints.ResendAsync).RequireRateLimiting("candidate-register");
api.MapPost("/auth/forgot-password", EmailAuthEndpoints.ForgotPasswordAsync).RequireRateLimiting("candidate-register");
api.MapPost("/auth/reset-password", EmailAuthEndpoints.ResetPasswordAsync).RequireRateLimiting("candidate-register");
api.MapPost("/auth/logout", AdminAuth.LogoutAsync).AddEndpointFilter<AdminAuthFilter>();
api.MapGet("/auth/me", AdminAuth.MeAsync).AddEndpointFilter<AdminAuthFilter>();
CandidateProductEndpoints.Map(api);
AccountEndpoints.Map(api);
AdminCatalogEndpoints.Map(api);
ReportFeedbackEndpoints.Map(api);
api.MapGet("/profiles", async (Npgsql.NpgsqlDataSource db, CancellationToken ct) =>
{
    var items = new List<object>();
    await using var conn = await db.OpenConnectionAsync(ct);
    await using var cmd = new Npgsql.NpgsqlCommand("""
        SELECT p.id,p.name,p.role,p.target_level,
          COALESCE((SELECT json_agg(json_build_object('id',t.id,'name',t.name) ORDER BY t.name)
            FROM profile_technology pt JOIN technology t ON t.id=pt.technology_id WHERE pt.profile_id=p.id),'[]'::json)::text
        FROM test_profile p ORDER BY p.role,p.target_level
        """, conn);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct)) items.Add(new { id = reader.GetGuid(0), name = reader.GetString(1), role = reader.GetString(2), targetLevel = reader.GetString(3), technologies = System.Text.Json.JsonSerializer.Deserialize<object[]>(reader.GetString(4)) });
    return Results.Ok(items);
});
api.MapGet("/technologies", async (Npgsql.NpgsqlDataSource db, CancellationToken ct) =>
{
    var items = new List<object>();
    await using var conn = await db.OpenConnectionAsync(ct);
    await using var cmd = new Npgsql.NpgsqlCommand("SELECT id,name FROM technology ORDER BY name", conn);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
    {
        var name = reader.GetString(1);
        var category = name switch
        {
            "C" or "C++" or "C#" or "Dart" or "Go" or "Java" or "JavaScript" or "Kotlin" or "PHP" or "Python" or "Ruby" or "Rust" or "Swift" or "TypeScript" => "Языки программирования",
            "PostgreSQL" or "MySQL" or "MongoDB" or "Redis" => "Базы данных",
            "Angular" or "Flutter" or "React" or "Spring Boot" or "Node.js" or ".NET" => "Фреймворки и платформы",
            "Docker" or "Kubernetes" or "AWS" or "Azure" or "Google Cloud" => "Инструменты и облака",
            _ => "Другое"
        };
        items.Add(new { id = reader.GetGuid(0), name, category });
    }
    return Results.Ok(items);
});
api.MapGet("/interviews/mine", async (HttpContext context, Npgsql.NpgsqlDataSource db, CancellationToken ct) =>
{
    if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession account)
        return Results.Problem(statusCode: StatusCodes.Status401Unauthorized);
    var items = new List<object>();
    await using var conn = await db.OpenConnectionAsync(ct);
    await using var cmd = new Npgsql.NpgsqlCommand("""
        SELECT i.id,COALESCE(i.profile_snapshot->>'role',p.role) || ' · ' || COALESCE(i.config_snapshot->>'target_level',p.target_level),i.status,i.finish_reason,i.created_at,
               (SELECT r.narrative_status FROM interview_report r WHERE r.interview_id=i.id ORDER BY r.report_version DESC LIMIT 1)
        FROM interview i JOIN test_profile p ON p.id=i.profile_id
        WHERE i.owner_user_id=@user ORDER BY i.created_at DESC LIMIT 50
        """, conn);
    cmd.Parameters.AddWithValue("user", account.UserId);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    while (await reader.ReadAsync(ct))
        items.Add(new { id = reader.GetGuid(0), profile = reader.GetString(1), status = reader.GetString(2),
            finishReason = reader.IsDBNull(3) ? null : reader.GetString(3), createdAt = reader.GetFieldValue<DateTimeOffset>(4),
            narrativeStatus = reader.IsDBNull(5) ? null : reader.GetString(5) });
    return Results.Ok(items);
}).AddEndpointFilter<CandidateAuthFilter>();

api.MapPost("/interviews", async (CreateInterviewDto request, HttpContext context, Npgsql.NpgsqlDataSource db, InterviewService service, CancellationToken ct) =>
{
    if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession account)
        return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Sign in required", detail: "Create a candidate account or sign in before starting an interview.");
    if (request.ProfileId == Guid.Empty || request.ClientRequestId == Guid.Empty ||
        !InterviewAccessFilter.TryDecodeToken(request.AccessToken, out var accessToken))
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid interview request",
            detail: "A profile, request ID, and 32-byte interview access token are required.");
    var mode = (request.Mode ?? "practice").Trim().ToLowerInvariant();
    if (mode is not ("quick" or "practice" or "mock"))
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown interview mode");
    var questionType = (request.QuestionType ?? "practice").Trim().ToLowerInvariant();
    if (questionType is not ("theory" or "practice"))
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown question type");
    int planTurnLimit, monthlyLimit, interviewsUsed; string[] allowedModes; string planCode;
    await using (var planConnection = await db.OpenConnectionAsync(ct))
    await using (var planCommand = new Npgsql.NpgsqlCommand("""
        SELECT p.code,p.max_turns,p.monthly_interview_limit,p.allowed_modes,
          COALESCE((SELECT u.interviews_started FROM subscription_usage u WHERE u.user_id=@user
            AND u.period_start=date_trunc('month',timezone('UTC',now()))::date),0)
        FROM user_subscription s JOIN subscription_plan p ON p.id=s.plan_id
        WHERE s.user_id=@user AND p.is_active
        """, planConnection))
    {
        planCommand.Parameters.AddWithValue("user", account.UserId);
        await using var reader = await planCommand.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Subscription required", detail: "Choose a subscription plan before starting an interview.");
        planCode = reader.GetString(0); planTurnLimit = reader.GetInt32(1); monthlyLimit = reader.GetInt32(2);
        allowedModes = reader.GetFieldValue<string[]>(3); interviewsUsed = reader.GetInt32(4);
    }
    if (!allowedModes.Contains(mode, StringComparer.Ordinal))
        return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Mode unavailable", detail: "This interview mode is not included in your plan.");
    if (interviewsUsed >= monthlyLimit)
        return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Monthly limit reached", detail: "The interview limit for your current plan has been reached.");
    var modeTurnLimit = mode == "quick" ? 5 : planTurnLimit;
    var interviewTurnLimit = Math.Min(maxTurns, Math.Min(planTurnLimit, modeTurnLimit));
    var followupLimit = mode == "mock" ? 0 : mode == "quick" ? 1 : maxFollowups;
    await using var conn = await db.OpenConnectionAsync(ct);
    string name, role, level;
    await using (var cmd = new Npgsql.NpgsqlCommand("SELECT name,role,target_level FROM test_profile WHERE id=@id", conn))
    {
        cmd.Parameters.AddWithValue("id", request.ProfileId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Profile not found",
                detail: "Choose an available profile and try again.");
        name = reader.GetString(0); role = reader.GetString(1); level = reader.GetString(2);
    }
    level = request.TargetLevel?.Trim() ?? level;
    if (level is not ("Junior" or "Middle" or "Senior"))
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid grade", detail: "Choose Junior, Middle, or Senior.");
    name = role;
    var interviewLanguage = (request.InterviewLanguage ?? "ru").Trim().ToLowerInvariant();
    if (interviewLanguage is not ("ru" or "en"))
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid interview language");
    var technologyIds = request.TechnologyIds?.Distinct().ToArray() ?? [];
    if (technologyIds.Length == 0)
    {
        await using var cmd = new Npgsql.NpgsqlCommand("SELECT technology_id FROM profile_technology WHERE profile_id=@id ORDER BY technology_id", conn);
        cmd.Parameters.AddWithValue("id", request.ProfileId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var defaults = new List<Guid>();
        while (await reader.ReadAsync(ct)) defaults.Add(reader.GetGuid(0));
        technologyIds = defaults.ToArray();
    }
    if (technologyIds.Length is < 1 or > 12)
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid technology stack", detail: "Choose from 1 to 12 programming languages and technologies.");
    var technologies = new List<string>();
    await using (var cmd = new Npgsql.NpgsqlCommand("SELECT name FROM technology WHERE id=ANY(@ids) ORDER BY name", conn))
    {
        cmd.Parameters.Add(new Npgsql.NpgsqlParameter("ids", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Uuid) { Value = technologyIds });
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) technologies.Add(reader.GetString(0));
    }
    if (technologies.Count != technologyIds.Length)
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown technology in stack");
    var snapshot = System.Text.Json.JsonSerializer.Serialize(new { profileId=request.ProfileId, name, role, targetLevel=level, technologies, interviewLanguage, mode, questionType });
    var goals = new List<InterviewForge.Domain.Rules.CoverageGoal>();
    const string goalSql = """
        SELECT c.id, v.id, co.id, (c.level=@level), co.is_critical, CASE WHEN c.level=@level THEN 0 ELSE 1 END
        FROM criterion c JOIN competency co ON co.id=c.competency_id
        JOIN test_profile p ON p.id=@profileId
        JOIN LATERAL (SELECT id FROM criterion_version WHERE criterion_id=c.id AND status='approved' ORDER BY version DESC LIMIT 1) v ON true
        WHERE c.level IN (@level, CASE @level WHEN 'Senior' THEN 'Middle' WHEN 'Middle' THEN 'Junior' ELSE 'Junior' END)
          AND (NOT EXISTS (SELECT 1 FROM criterion_role crx WHERE crx.criterion_id=c.id)
               OR EXISTS (SELECT 1 FROM criterion_role crx WHERE crx.criterion_id=c.id AND crx.role_key=lower(trim(p.role))))
          AND (NOT EXISTS (SELECT 1 FROM criterion_technology ctx WHERE ctx.criterion_id=c.id)
               OR EXISTS (SELECT 1 FROM criterion_technology ctx WHERE ctx.criterion_id=c.id AND ctx.technology_id=ANY(@technologyIds)))
        ORDER BY co.is_critical DESC, c.id
        """;
    await using (var cmd = new Npgsql.NpgsqlCommand(goalSql, conn))
    {
        cmd.Parameters.AddWithValue("profileId", request.ProfileId);
        cmd.Parameters.AddWithValue("level", level);
        cmd.Parameters.Add(new Npgsql.NpgsqlParameter("technologyIds", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Uuid) { Value = technologyIds });
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var priority = 0;
        while (await reader.ReadAsync(ct)) goals.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetBoolean(3), reader.GetBoolean(4), priority++));
    }
    var config = System.Text.Json.JsonSerializer.Serialize(new
    {
        max_turns = interviewTurnLimit,
        max_followups = followupLimit,
        mode,
        question_type = questionType,
        target_level = level,
        technology_ids = technologyIds,
        technologies,
        interview_language = interviewLanguage,
        subscription_plan = planCode,
        coverage_partial = false,
        calculation_version = scoringSection["CalculationVersion"] ?? "v1",
        min_meaningful_answers = minMeaningfulAnswers,
        min_criteria_for_critical_competency = minCriteriaForCritical,
        prompt_version = llmOptions.PromptVersion,
        ai_provider = llmOptions.Provider,
        ai_model = llmOptions.Model,
        scoring = new
        {
            penalty_major = scoringParams.PenaltyMajor, penalty_minor = scoringParams.PenaltyMinor, penalty_cap = scoringParams.PenaltyCap,
            k_base = scoringParams.KBase, n_cap = scoringParams.NCap, half_life_days = scoringParams.HalfLifeDays,
            prior_alpha = scoringParams.PriorAlpha, prior_beta = scoringParams.PriorBeta,
            level_confirm_lower_bound = scoringParams.LevelConfirmLowerBound, interval_percent = scoringParams.IntervalPercent
        }
    });
    var result = await service.CreateAsync(new(request.ProfileId, request.ClientRequestId, snapshot, goals,
        interviewTurnLimit, mode == "quick" ? Math.Min(reserveTurns, 1) : reserveTurns, generateAttempts, config, account.UserId), ct);
    var tokenHash = SHA256.HashData(accessToken);
    await using (var tokenCommand = new Npgsql.NpgsqlCommand("""
        UPDATE interview SET access_token_hash=@hash
        WHERE id=@id AND (access_token_hash IS NULL OR access_token_hash=@hash)
        RETURNING id
        """, conn))
    {
        tokenCommand.Parameters.AddWithValue("id", result.InterviewId);
        tokenCommand.Parameters.AddWithValue("hash", tokenHash);
        if (await tokenCommand.ExecuteScalarAsync(ct) is null)
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Interview request conflict",
                detail: "This request ID is already associated with a different access token.");
    }
    return Results.Ok(result);
}).RequireRateLimiting("interview-create").AddEndpointFilter<CandidateAuthFilter>();

api.MapPost("/interviews/{id:guid}/answers", async (Guid id, AcceptAnswerDto request, InterviewService service, CancellationToken ct) =>
{
    if (request.TurnId == Guid.Empty || request.ClientMessageId == Guid.Empty || string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 20000)
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid answer",
            detail: "A turn ID, message ID, and answer of at most 20,000 characters are required.");
    var result = await service.AcceptAnswerAsync(id, request.TurnId, request.ClientMessageId, request.Text,
        routeAttempts, evaluateAttempts, ct);
    return Results.Ok(result);
}).RequireRateLimiting("interview-answer").AddEndpointFilter<InterviewAccessFilter>();
api.MapPost("/interviews/{id:guid}/finish", async (Guid id, InterviewService service, CancellationToken ct) =>
    Results.Ok(await service.FinishAsync(id, finalizeDeadlineMinutes, finalizeAttempts, ct))).AddEndpointFilter<InterviewAccessFilter>();
api.MapGet("/interviews/{id:guid}", async (Guid id, Npgsql.NpgsqlDataSource db, CancellationToken ct) =>
{
    await using var conn = await db.OpenConnectionAsync(ct);
    await using var cmd = new Npgsql.NpgsqlCommand("""
        SELECT i.status,i.finish_reason,i.failure_reason,i.last_event_seq,
          t.id,t.seq,t.status,t.question_text,
          COALESCE(h.turns,'[]'::jsonb)::text
        FROM interview i LEFT JOIN LATERAL (SELECT * FROM turn WHERE interview_id=i.id ORDER BY seq DESC LIMIT 1) t ON true
        LEFT JOIN LATERAL (
          SELECT jsonb_agg(jsonb_build_object('id',tr.id,'seq',tr.seq,'status',tr.status,'question',tr.question_text,'answer',a.text) ORDER BY tr.seq) AS turns
          FROM turn tr LEFT JOIN answer a ON a.turn_id=tr.id WHERE tr.interview_id=i.id
        ) h ON true
        WHERE i.id=@id
        """, conn);
    cmd.Parameters.AddWithValue("id", id);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    if (!await reader.ReadAsync(ct)) return Results.NotFound();
    return Results.Ok(new { status=reader.GetString(0), finishReason=reader.IsDBNull(1)?null:reader.GetString(1), failureReason=reader.IsDBNull(2)?null:reader.GetString(2), lastEventSeq=reader.GetInt64(3), turn=reader.IsDBNull(4)?null:new { id=reader.GetGuid(4), seq=reader.GetInt32(5), status=reader.GetString(6), question=reader.IsDBNull(7)?null:reader.GetString(7) }, turns=System.Text.Json.JsonSerializer.Deserialize<object>(reader.GetString(8)) });
}).AddEndpointFilter<InterviewAccessFilter>();
api.MapGet("/interviews/{id:guid}/report", async (Guid id, Npgsql.NpgsqlDataSource db, CancellationToken ct) =>
{
    await using var conn = await db.OpenConnectionAsync(ct);
    await using var cmd = new Npgsql.NpgsqlCommand("""
        SELECT i.status,r.report_version,r.snapshot,r.narrative,r.narrative_status,r.narrative_error
        FROM interview i LEFT JOIN LATERAL (SELECT * FROM interview_report WHERE interview_id=i.id ORDER BY report_version DESC LIMIT 1) r ON true
        WHERE i.id=@id
        """, conn);
    cmd.Parameters.AddWithValue("id", id);
    await using var reader = await cmd.ExecuteReaderAsync(ct);
    if (!await reader.ReadAsync(ct)) return Results.NotFound();
    var status = reader.GetString(0);
    if (status == "finishing") return Results.Json(new { status="pending" }, statusCode: StatusCodes.Status202Accepted);
    if (status == "failed") return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Report unavailable", detail: "The interview failed before producing a report.");
    if (status != "completed") return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Interview is still active", detail: "Finish the interview before requesting its report.");
    if (reader.IsDBNull(1)) return Results.NotFound();
    return Results.Ok(new { version=reader.GetInt32(1), snapshot=reader.GetString(2), narrative=reader.IsDBNull(3)?null:reader.GetString(3), narrativeStatus=reader.GetString(4), narrativeError=reader.IsDBNull(5)?null:reader.GetString(5) });
}).AddEndpointFilter<InterviewAccessFilter>();
api.MapPost("/interviews/{id:guid}/report/narrative/regenerate", async (Guid id, ReportService reports, CancellationToken ct) =>
{
    var (outcome, version) = await reports.RegenerateNarrativeAsync(id, ct);
    return outcome switch
    {
        ReportService.RegenerateOutcome.Started => Results.Accepted($"/api/v1/interviews/{id}/report", new { status = "pending", version }),
        ReportService.RegenerateOutcome.AlreadyPending => Results.Accepted($"/api/v1/interviews/{id}/report", new { status = "pending", version }),
        ReportService.RegenerateOutcome.NotCompleted => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Interview is not completed", detail: "Narrative can be regenerated only after interview completion."),
        _ => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Report not found")
    };
}).AddEndpointFilter<InterviewAccessFilter>();
api.MapGet("/interviews/{id:guid}/stream", async (Guid id, HttpContext context, Npgsql.NpgsqlDataSource db) =>
{
    var after = long.TryParse(context.Request.Headers["Last-Event-ID"], out var headerSeq) ? headerSeq :
        long.TryParse(context.Request.Query["after"], out var querySeq) ? querySeq : 0;
    after = Math.Max(0, after);
    context.Response.StatusCode = StatusCodes.Status200OK;
    context.Response.ContentType = "text/event-stream";
    context.Response.Headers.CacheControl = "no-cache";
    context.Response.Headers.Append("X-Accel-Buffering", "no");
    var ct = context.RequestAborted;
    await using var conn = await db.OpenConnectionAsync(ct);
    await using (var listen = new Npgsql.NpgsqlCommand("LISTEN interview_events", conn))
        await listen.ExecuteNonQueryAsync(ct);
    await context.Response.WriteAsync($"event: snapshot\ndata: {{\"after\":{after}}}\n\n", ct);
    await context.Response.Body.FlushAsync(ct);
    while (!ct.IsCancellationRequested)
    {
        await using var cmd = new Npgsql.NpgsqlCommand("SELECT seq,type,payload::text FROM interview_event WHERE interview_id=@id AND seq>@after ORDER BY seq LIMIT 200", conn);
        cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("after", after);
        var events = new List<(long Seq,string Type,string Payload)>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) events.Add((reader.GetInt64(0),reader.GetString(1),reader.GetString(2)));
        foreach (var item in events)
        {
            after = item.Seq;
            await context.Response.WriteAsync($"id: {item.Seq}\nevent: {item.Type}\ndata: {item.Payload}\n\n", ct);
        }
        if (events.Count > 0)
        {
            await context.Response.Body.FlushAsync(ct);
            continue;
        }
        var notified = await conn.WaitAsync(TimeSpan.FromSeconds(15), ct);
        if (!notified)
        {
            await context.Response.WriteAsync(": heartbeat\n\n", ct);
            await context.Response.Body.FlushAsync(ct);
        }
    }
}).Produces(StatusCodes.Status200OK, contentType: "text/event-stream").AddEndpointFilter<InterviewAccessFilter>();

app.Run();

record CreateInterviewDto(Guid ProfileId, Guid ClientRequestId, string? AccessToken, string? Mode = null,
    string? TargetLevel = null, Guid[]? TechnologyIds = null, string? InterviewLanguage = null,
    string? QuestionType = null);
record AcceptAnswerDto(Guid TurnId, Guid ClientMessageId, string Text);
