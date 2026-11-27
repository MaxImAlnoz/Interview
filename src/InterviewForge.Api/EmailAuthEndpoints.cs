using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Npgsql;

public sealed record EmailCodeRequest(string Email, string Code);
public sealed record PasswordResetRequest(string Email, string Code, string NewPassword);
public sealed record EmailOnlyRequest(string Email);

public static class EmailAuthEndpoints
{
    private static readonly PasswordHasher<AdminUser> Hasher = new();
    private static byte[] HashCode(string code) => SHA256.HashData(Encoding.ASCII.GetBytes(code));

    public static async Task<IResult> VerifyAsync(EmailCodeRequest request, NpgsqlDataSource db, CancellationToken ct)
    {
        var email = AdminAuth.NormalizeEmail(request.Email ?? "");
        if (request.Code?.Length != 6 || !request.Code.All(char.IsAsciiDigit))
            return Results.Problem(statusCode: 400, title: "Invalid code", detail: "Введите шестизначный код из письма.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        Guid userId; string actualEmail, name;
        await using (var cmd = new NpgsqlCommand("""
            SELECT u.id,u.email,u.display_name FROM app_user u
            JOIN app_user_role ur ON ur.user_id=u.id JOIN app_role r ON r.id=ur.role_id AND r.code='candidate'
            WHERE u.normalized_email=@email AND u.email_verified_at IS NULL FOR UPDATE OF u
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("email", email);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.Problem(statusCode: 400, title: "Code invalid or expired");
            userId = reader.GetGuid(0); actualEmail = reader.GetString(1); name = reader.GetString(2);
        }
        await using (var code = new NpgsqlCommand("""
            UPDATE email_verification_code SET attempts=attempts+1,
              consumed_at=CASE WHEN code_hash=@hash AND expires_at>now() AND attempts<5 THEN now() ELSE consumed_at END
            WHERE id=(SELECT id FROM email_verification_code WHERE user_id=@user AND purpose='verify_email'
              AND consumed_at IS NULL AND expires_at>now() AND attempts<5 ORDER BY created_at DESC LIMIT 1)
            RETURNING (code_hash=@hash AND consumed_at IS NOT NULL)
            """, conn, tx))
        {
            code.Parameters.AddWithValue("user", userId); code.Parameters.AddWithValue("hash", HashCode(request.Code));
            if (await code.ExecuteScalarAsync(ct) is not true)
            { await tx.RollbackAsync(ct); return Results.Problem(statusCode: 400, title: "Code invalid or expired", detail: "Запросите новый код и попробуйте снова."); }
        }
        await using (var verify = new NpgsqlCommand("UPDATE app_user SET email_verified_at=now(),updated_at=now() WHERE id=@id", conn, tx))
        { verify.Parameters.AddWithValue("id", userId); await verify.ExecuteNonQueryAsync(ct); }
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+','-').Replace('/','_');
        var expires = DateTimeOffset.UtcNow.AddHours(12);
        await using (var session = new NpgsqlCommand("INSERT INTO app_session(user_id,token_hash,expires_at) VALUES(@id,@hash,@expires)", conn, tx))
        { session.Parameters.AddWithValue("id", userId); session.Parameters.AddWithValue("hash", SHA256.HashData(Encoding.ASCII.GetBytes(token))); session.Parameters.AddWithValue("expires", expires); await session.ExecuteNonQueryAsync(ct); }
        await tx.CommitAsync(ct);
        return Results.Ok(new { accessToken=token, tokenType="Bearer", expiresAt=expires, user=new { id=userId,email=actualEmail,displayName=name,roles=new[]{"candidate"} } });
    }

    public static async Task<IResult> ResendAsync(EmailOnlyRequest request, NpgsqlDataSource db, EmailCodeService mailer, CancellationToken ct)
        => await IssueAsync(request.Email, "verify_email", "Подтверждение почты InterviewForge", db, mailer, ct);

    public static async Task<IResult> ForgotPasswordAsync(EmailOnlyRequest request, NpgsqlDataSource db, EmailCodeService mailer, CancellationToken ct)
        => await IssueAsync(request.Email, "reset_password", "Код сброса пароля InterviewForge", db, mailer, ct, generic: true);

    private static async Task<IResult> IssueAsync(string emailInput, string purpose, string subject, NpgsqlDataSource db,
        EmailCodeService mailer, CancellationToken ct, bool generic=false)
    {
        var email = AdminAuth.NormalizeEmail(emailInput ?? "");
        await using var conn = await db.OpenConnectionAsync(ct);
        Guid? userId=null; string? recipient=null;
        await using (var find = new NpgsqlCommand("""
            SELECT u.id,u.email FROM app_user u JOIN app_user_role ur ON ur.user_id=u.id JOIN app_role r ON r.id=ur.role_id
            WHERE u.normalized_email=@email AND r.code='candidate' AND u.is_active
              AND ((@purpose='verify_email' AND u.email_verified_at IS NULL) OR (@purpose='reset_password' AND u.email_verified_at IS NOT NULL))
            """,conn))
        { find.Parameters.AddWithValue("email",email); find.Parameters.AddWithValue("purpose",purpose); await using var reader=await find.ExecuteReaderAsync(ct); if(await reader.ReadAsync(ct)){userId=reader.GetGuid(0);recipient=reader.GetString(1);} }
        if(userId is null) return generic ? Results.Ok(new { message="Если аккаунт найден, код отправлен." }) : Results.Problem(statusCode:404,title:"Account not found");
        var code=RandomNumberGenerator.GetInt32(0,1_000_000).ToString("D6");
        await using(var tx=await conn.BeginTransactionAsync(ct))
        {
            await using(var old=new NpgsqlCommand("UPDATE email_verification_code SET consumed_at=now() WHERE user_id=@id AND purpose=@purpose AND consumed_at IS NULL",conn,tx))
            {old.Parameters.AddWithValue("id",userId.Value);old.Parameters.AddWithValue("purpose",purpose);await old.ExecuteNonQueryAsync(ct);}
            await using(var insert=new NpgsqlCommand("INSERT INTO email_verification_code(user_id,purpose,code_hash,expires_at) VALUES(@id,@purpose,@hash,now()+interval '10 minutes')",conn,tx))
            {insert.Parameters.AddWithValue("id",userId.Value);insert.Parameters.AddWithValue("purpose",purpose);insert.Parameters.AddWithValue("hash",HashCode(code));await insert.ExecuteNonQueryAsync(ct);}
            await tx.CommitAsync(ct);
        }
        await mailer.SendAsync(recipient!,subject,code,ct);
        return generic ? Results.Ok(new { message="Если аккаунт найден, код отправлен." }) : Results.Accepted(value: new { email=recipient });
    }

    public static async Task<IResult> ResetPasswordAsync(PasswordResetRequest request,NpgsqlDataSource db,CancellationToken ct)
    {
        if(request.Code?.Length!=6 || !request.Code.All(char.IsAsciiDigit) || request.NewPassword is null || request.NewPassword.Length is <12 or >1024)
            return Results.Problem(statusCode:400,title:"Invalid reset request",detail:"Введите код из письма и пароль не короче 12 символов.");
        await using var conn=await db.OpenConnectionAsync(ct); await using var tx=await conn.BeginTransactionAsync(ct);
        Guid id;string email,name;
        await using(var find=new NpgsqlCommand("SELECT u.id,u.email,u.display_name FROM app_user u JOIN app_user_role ur ON ur.user_id=u.id JOIN app_role r ON r.id=ur.role_id AND r.code='candidate' WHERE u.normalized_email=@email AND u.email_verified_at IS NOT NULL FOR UPDATE OF u",conn,tx))
        {find.Parameters.AddWithValue("email",AdminAuth.NormalizeEmail(request.Email??""));await using var reader=await find.ExecuteReaderAsync(ct);if(!await reader.ReadAsync(ct))return Results.Problem(statusCode:400,title:"Code invalid or expired");id=reader.GetGuid(0);email=reader.GetString(1);name=reader.GetString(2);}
        await using(var code=new NpgsqlCommand("""
            UPDATE email_verification_code SET attempts=attempts+1,
              consumed_at=CASE WHEN code_hash=@hash AND expires_at>now() AND attempts<5 THEN now() ELSE consumed_at END
            WHERE id=(SELECT id FROM email_verification_code WHERE user_id=@user AND purpose='reset_password' AND consumed_at IS NULL AND expires_at>now() AND attempts<5 ORDER BY created_at DESC LIMIT 1)
            RETURNING (code_hash=@hash AND consumed_at IS NOT NULL)
            """,conn,tx))
        {code.Parameters.AddWithValue("user",id);code.Parameters.AddWithValue("hash",HashCode(request.Code));if(await code.ExecuteScalarAsync(ct) is not true){await tx.RollbackAsync(ct);return Results.Problem(statusCode:400,title:"Code invalid or expired",detail:"Запросите новый код и попробуйте снова.");}}
        var user=new AdminUser(id,email,name,"");var hash=Hasher.HashPassword(user,request.NewPassword);
        await using(var update=new NpgsqlCommand("UPDATE app_user SET password_hash=@hash,failed_login_count=0,locked_until=NULL,updated_at=now() WHERE id=@id; UPDATE app_session SET revoked_at=COALESCE(revoked_at,now()) WHERE user_id=@id",conn,tx))
        {update.Parameters.AddWithValue("hash",hash);update.Parameters.AddWithValue("id",id);await update.ExecuteNonQueryAsync(ct);}
        await tx.CommitAsync(ct);return Results.Ok(new { message="Пароль обновлён. Войдите с новым паролем." });
    }
}
