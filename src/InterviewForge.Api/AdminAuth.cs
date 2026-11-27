using System.Security.Cryptography;
using System.Text;
using System.Net.Mail;
using Microsoft.AspNetCore.Identity;
using Npgsql;

public sealed record AdminUser(Guid Id, string Email, string DisplayName, string PasswordHash);
public sealed record AdminSession(Guid UserId, string Email, string DisplayName, IReadOnlySet<string> Roles);
public sealed record AdminLoginRequest(string Email, string Password);
public sealed record CandidateRegisterRequest(string Email, string DisplayName, string Password);

public static class AdminAuth
{
    private static readonly PasswordHasher<AdminUser> Hasher = new();
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);

    public static async Task<IResult> RegisterCandidateAsync(
        CandidateRegisterRequest request,
        NpgsqlDataSource db,
        EmailCodeService emailService,
        CancellationToken ct)
    {
        var email = request.Email?.Trim() ?? "";
        var name = request.DisplayName?.Trim() ?? "";
        if (email.Length is < 3 or > 320 || !MailAddress.TryCreate(email, out var address) ||
            !string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase) ||
            name.Length is < 2 or > 120 || request.Password is null || request.Password.Length is < 12 or > 1024)
            return Problem(StatusCodes.Status400BadRequest, "Invalid registration", "Enter a valid email, display name, and password of at least 12 characters.");

        var normalized = NormalizeEmail(email);
        var user = new AdminUser(Guid.NewGuid(), email, name, "");
        var passwordHash = Hasher.HashPassword(user, request.Password);
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await using (var insert = new NpgsqlCommand("""
                INSERT INTO app_user(id,email,normalized_email,display_name,password_hash,email_verified_at)
                VALUES(@id,@email,@normalized,@name,@hash,NULL)
                """, conn, tx))
            {
                insert.Parameters.AddWithValue("id", user.Id);
                insert.Parameters.AddWithValue("email", email);
                insert.Parameters.AddWithValue("normalized", normalized);
                insert.Parameters.AddWithValue("name", name);
                insert.Parameters.AddWithValue("hash", passwordHash);
                await insert.ExecuteNonQueryAsync(ct);
            }
            await using (var grant = new NpgsqlCommand("""
                INSERT INTO app_user_role(user_id,role_id)
                SELECT @user,id FROM app_role WHERE code='candidate' ON CONFLICT DO NOTHING
                """, conn, tx))
            {
                grant.Parameters.AddWithValue("user", user.Id);
                await grant.ExecuteNonQueryAsync(ct);
            }
            await using (var plan = new NpgsqlCommand("""
                INSERT INTO user_subscription(user_id,plan_id)
                SELECT @user,id FROM subscription_plan WHERE code='free'
                """, conn, tx))
            {
                plan.Parameters.AddWithValue("user", user.Id);
                if (await plan.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Бесплатный план не настроен.");
            }
            await using (var codeCommand = new NpgsqlCommand("INSERT INTO email_verification_code(user_id,purpose,code_hash,expires_at) VALUES(@id,'verify_email',@hash,now()+interval '10 minutes')", conn, tx))
            {
                codeCommand.Parameters.AddWithValue("id", user.Id);
                codeCommand.Parameters.AddWithValue("hash", SHA256.HashData(Encoding.ASCII.GetBytes(code)));
                await codeCommand.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
            await emailService.SendAsync(email, "Подтверждение почты InterviewForge", code, ct);
            return Results.Accepted(value: new { email, requiresEmailVerification = true });
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation)
        {
            await tx.RollbackAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "Account already exists", "An account with this email is already registered.");
        }
    }

    public static async Task EnsureBootstrapAdminAsync(
        NpgsqlDataSource db,
        IConfiguration configuration,
        ILogger logger,
        CancellationToken ct)
    {
        var email = configuration["AdminBootstrap:Email"]?.Trim();
        var password = configuration["AdminBootstrap:Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            logger.LogInformation("Bootstrap admin is not configured; admin sign-in remains disabled until credentials are supplied.");
            return;
        }
        if (password.Length < 12)
            throw new InvalidOperationException("AdminBootstrap:Password must contain at least 12 characters.");

        var normalized = NormalizeEmail(email);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var exists = new NpgsqlCommand("SELECT 1 FROM app_user WHERE normalized_email=@email", conn, tx))
        {
            exists.Parameters.AddWithValue("email", normalized);
            if (await exists.ExecuteScalarAsync(ct) is not null)
            {
                await tx.CommitAsync(ct);
                return; // Never reset a password on API startup.
            }
        }

        var user = new AdminUser(Guid.NewGuid(), email, "Администратор", string.Empty);
        var hash = Hasher.HashPassword(user, password);
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO app_user(id,email,normalized_email,display_name,password_hash)
            VALUES(@id,@email,@normalized,@name,@hash)
            """, conn, tx))
        {
            insert.Parameters.AddWithValue("id", user.Id);
            insert.Parameters.AddWithValue("email", email);
            insert.Parameters.AddWithValue("normalized", normalized);
            insert.Parameters.AddWithValue("name", user.DisplayName);
            insert.Parameters.AddWithValue("hash", hash);
            await insert.ExecuteNonQueryAsync(ct);
        }
        await using (var grant = new NpgsqlCommand("""
            INSERT INTO app_user_role(user_id,role_id)
            SELECT @userId,id FROM app_role WHERE code='admin'
            ON CONFLICT DO NOTHING
            """, conn, tx))
        {
            grant.Parameters.AddWithValue("userId", user.Id);
            await grant.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        logger.LogInformation("Created bootstrap admin account {Email}; the initial password was read from configuration and stored as a hash.", email);
    }

    public static async Task EnsureCourseworkRoleAccountsAsync(NpgsqlDataSource db, ILogger logger, CancellationToken ct)
    {
        (string Login, string LegacyLogin, string Password, string Name, string Role)[] accounts =
        [
            ("admin@admin", "admin", "admin", "Администратор курса", "admin"),
            ("caed@caed", "caed", "caed", "Редактор каталога курса", "catalog_editor"),
            ("exre@exre", "exre", "exre", "Эксперт курса", "expert_reviewer")
        ];
        await using var conn = await db.OpenConnectionAsync(ct);
        foreach (var account in accounts)
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            Guid? userId = null;
            string? existingLogin = null;
            await using (var exists = new NpgsqlCommand("""
                SELECT id, normalized_email FROM app_user
                WHERE normalized_email IN (@login, @legacy)
                ORDER BY CASE WHEN normalized_email=@login THEN 0 ELSE 1 END
                LIMIT 1 FOR UPDATE
                """, conn, tx))
            {
                exists.Parameters.AddWithValue("login", NormalizeEmail(account.Login));
                exists.Parameters.AddWithValue("legacy", NormalizeEmail(account.LegacyLogin));
                await using var reader = await exists.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    userId = reader.GetGuid(0);
                    existingLogin = reader.GetString(1);
                }
            }
            if (userId is not null && existingLogin != NormalizeEmail(account.Login))
            {
                await using var rename = new NpgsqlCommand("""
                    UPDATE app_user SET email=@login, normalized_email=@normalized, updated_at=now()
                    WHERE id=@id
                    """, conn, tx);
                rename.Parameters.AddWithValue("login", account.Login);
                rename.Parameters.AddWithValue("normalized", NormalizeEmail(account.Login));
                rename.Parameters.AddWithValue("id", userId.Value);
                await rename.ExecuteNonQueryAsync(ct);
            }
            if (userId is null)
            {
                var id = Guid.NewGuid();
                var user = new AdminUser(id, account.Login, account.Name, "");
                var passwordHash = Hasher.HashPassword(user, account.Password);
                await using (var insert = new NpgsqlCommand("""
                    INSERT INTO app_user(id,email,normalized_email,display_name,password_hash,email_verified_at)
                    VALUES(@id,@login,@normalized,@name,@hash,now())
                    """, conn, tx))
                {
                    insert.Parameters.AddWithValue("id", id);
                    insert.Parameters.AddWithValue("login", account.Login);
                    insert.Parameters.AddWithValue("normalized", NormalizeEmail(account.Login));
                    insert.Parameters.AddWithValue("name", account.Name);
                    insert.Parameters.AddWithValue("hash", passwordHash);
                    await insert.ExecuteNonQueryAsync(ct);
                }
                userId = id;
            }
            await using (var grant = new NpgsqlCommand("""
                INSERT INTO app_user_role(user_id,role_id)
                SELECT @user,id FROM app_role WHERE code=@role ON CONFLICT DO NOTHING
                """, conn, tx))
            {
                grant.Parameters.AddWithValue("user", userId.Value);
                grant.Parameters.AddWithValue("role", account.Role);
                await grant.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        logger.LogWarning("Coursework demo role accounts are enabled for Development only. Change their passwords before using non-demo data.");
    }

    public static async Task<IResult> LoginAsync(
        AdminLoginRequest request,
        NpgsqlDataSource db,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || request.Email.Length > 320 ||
            string.IsNullOrEmpty(request.Password) || request.Password.Length > 1024)
            return Problem(StatusCodes.Status400BadRequest, "Invalid login", "Enter a login and password.");

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        Guid id;
        string email, displayName, passwordHash;
        int failed;
        DateTimeOffset? lockedUntil;
        bool active;
        await using (var find = new NpgsqlCommand("""
            SELECT id,email,display_name,password_hash,failed_login_count,locked_until,is_active
            FROM app_user WHERE normalized_email=@email
              AND NOT EXISTS (SELECT 1 FROM app_user_role ur JOIN app_role r ON r.id=ur.role_id
                              WHERE ur.user_id=app_user.id AND r.code='candidate' AND app_user.email_verified_at IS NULL)
            FOR UPDATE
            """, conn, tx))
        {
            find.Parameters.AddWithValue("email", NormalizeEmail(request.Email));
            await using var reader = await find.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                await tx.RollbackAsync(ct);
                return Problem(StatusCodes.Status401Unauthorized, "Invalid credentials", "Email or password is incorrect.");
            }
            id = reader.GetGuid(0);
            email = reader.GetString(1);
            displayName = reader.GetString(2);
            passwordHash = reader.GetString(3);
            failed = reader.GetInt32(4);
            lockedUntil = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5);
            active = reader.GetBoolean(6);
        }

        if (!active || lockedUntil > DateTimeOffset.UtcNow)
        {
            await tx.RollbackAsync(ct);
            return Problem(StatusCodes.Status401Unauthorized, "Invalid credentials", "Email or password is incorrect.");
        }

        var user = new AdminUser(id, email, displayName, passwordHash);
        if (Hasher.VerifyHashedPassword(user, passwordHash, request.Password) == PasswordVerificationResult.Failed)
        {
            failed++;
            await using var count = new NpgsqlCommand("""
                UPDATE app_user SET failed_login_count=@failed,
                    locked_until=CASE WHEN @failed >= 5 THEN now()+interval '15 minutes' ELSE NULL END,
                    updated_at=now() WHERE id=@id
                """, conn, tx);
            count.Parameters.AddWithValue("failed", failed);
            count.Parameters.AddWithValue("id", id);
            await count.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return Problem(StatusCodes.Status401Unauthorized, "Invalid credentials", "Email or password is incorrect.");
        }

        await using (var reset = new NpgsqlCommand("UPDATE app_user SET failed_login_count=0,locked_until=NULL,updated_at=now() WHERE id=@id", conn, tx))
        {
            reset.Parameters.AddWithValue("id", id);
            await reset.ExecuteNonQueryAsync(ct);
        }

        var token = NewToken();
        var expires = DateTimeOffset.UtcNow.Add(SessionLifetime);
        await using (var session = new NpgsqlCommand("INSERT INTO app_session(user_id,token_hash,expires_at) VALUES(@id,@hash,@expires)", conn, tx))
        {
            session.Parameters.AddWithValue("id", id);
            session.Parameters.AddWithValue("hash", HashToken(token));
            session.Parameters.AddWithValue("expires", expires);
            await session.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);

        var roles = await ReadRolesAsync(db, id, ct);
        return Results.Ok(new { accessToken = token, tokenType = "Bearer", expiresAt = expires, user = new { id, email, displayName, roles } });
    }

    public static async Task<IResult> LogoutAsync(HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        var token = Bearer(context.Request.Headers.Authorization.ToString());
        if (token is null) return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "A valid admin session is required.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("UPDATE app_session SET revoked_at=COALESCE(revoked_at,now()) WHERE token_hash=@hash", conn);
        cmd.Parameters.AddWithValue("hash", HashToken(token));
        await cmd.ExecuteNonQueryAsync(ct);
        return Results.NoContent();
    }

    public static async Task<IResult> MeAsync(HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession session)
            return Problem(StatusCodes.Status401Unauthorized, "Unauthorized", "A valid admin session is required.");
        var roles = await ReadRolesAsync(db, session.UserId, ct);
        return Results.Ok(new { id = session.UserId, session.Email, session.DisplayName, roles });
    }

    internal static string NormalizeEmail(string email) => email.Trim().ToUpperInvariant();

    internal static string? Bearer(string authorization)
    {
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var token = authorization[7..].Trim();
        return token.Length is >= 40 and <= 64 && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? token : null;
    }

    internal static byte[] HashToken(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));

    private static string NewToken()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<IReadOnlySet<string>> ReadRolesAsync(NpgsqlDataSource db, Guid userId, CancellationToken ct)
    {
        var roles = new HashSet<string>(StringComparer.Ordinal);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT r.code FROM app_user_role ur JOIN app_role r ON r.id=ur.role_id WHERE ur.user_id=@id ORDER BY r.code
            """, conn);
        cmd.Parameters.AddWithValue("id", userId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) roles.Add(reader.GetString(0));
        return roles;
    }

    private static IResult Problem(int status, string title, string detail)
        => Results.Problem(statusCode: status, title: title, detail: detail);
}

public sealed class AdminAuthFilter(NpgsqlDataSource db) : IEndpointFilter
{
    public const string SessionKey = "admin_session";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var token = AdminAuth.Bearer(context.HttpContext.Request.Headers.Authorization.ToString());
        if (token is null) return Unauthorized();

        await using var conn = await db.OpenConnectionAsync(context.HttpContext.RequestAborted);
        await using var cmd = new NpgsqlCommand("""
            SELECT u.id,u.email,u.display_name,r.code
            FROM app_session s JOIN app_user u ON u.id=s.user_id
            JOIN app_user_role ur ON ur.user_id=u.id JOIN app_role r ON r.id=ur.role_id
            WHERE s.token_hash=@hash AND s.revoked_at IS NULL AND s.expires_at>now() AND u.is_active
            """, conn);
        cmd.Parameters.AddWithValue("hash", AdminAuth.HashToken(token));
        await using var reader = await cmd.ExecuteReaderAsync(context.HttpContext.RequestAborted);
        Guid userId = default;
        string email = "", displayName = "";
        var roles = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(context.HttpContext.RequestAborted))
        {
            userId = reader.GetGuid(0);
            email = reader.GetString(1);
            displayName = reader.GetString(2);
            roles.Add(reader.GetString(3));
        }
        if (userId == default) return Unauthorized();
        context.HttpContext.Items[SessionKey] = new AdminSession(userId, email, displayName, roles);
        return await next(context);
    }

    private static IResult Unauthorized() => Results.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "Unauthorized",
        detail: "A valid admin session is required.");
}

public sealed class AdminRoleFilter(params string[] allowedRoles) : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (context.HttpContext.Items[AdminAuthFilter.SessionKey] is not AdminSession session)
            return ValueTask.FromResult<object?>(Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized"));
        if (!allowedRoles.Any(session.Roles.Contains))
            return ValueTask.FromResult<object?>(Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Forbidden", detail: "Your account does not have access to this operation."));
        return next(context);
    }
}

public sealed class CandidateAuthFilter(NpgsqlDataSource db) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var authResult = await new AdminAuthFilter(db).InvokeAsync(context, _ => ValueTask.FromResult<object?>(true));
        if (authResult is not true) return authResult;
        if (context.HttpContext.Items[AdminAuthFilter.SessionKey] is not AdminSession session || !session.Roles.Contains("candidate"))
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Candidate account required");
        return await next(context);
    }
}
