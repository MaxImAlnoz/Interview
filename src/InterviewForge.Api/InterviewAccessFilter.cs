using System.Security.Cryptography;
using Npgsql;

/// <summary>Capability-token authorization for interview-scoped endpoints.</summary>
public sealed class InterviewAccessFilter(NpgsqlDataSource db) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!Guid.TryParse(context.HttpContext.Request.RouteValues["id"]?.ToString(), out var interviewId))
            return Unauthorized();

        var authorization = context.HttpContext.Request.Headers["Authorization"].ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Unauthorized();
        var bearer = authorization[7..].Trim();
        await using var connection = await db.OpenConnectionAsync(context.HttpContext.RequestAborted);
        if (TryDecodeToken(bearer, out var token))
        {
            var suppliedHash = SHA256.HashData(token);
            await using var command = new NpgsqlCommand("SELECT access_token_hash FROM interview WHERE id=@id", connection);
            command.Parameters.AddWithValue("id", interviewId);
            var value = await command.ExecuteScalarAsync(context.HttpContext.RequestAborted);
            if (value is byte[] storedHash && storedHash.Length == suppliedHash.Length &&
                CryptographicOperations.FixedTimeEquals(storedHash, suppliedHash))
                return await next(context);
        }

        // A signed-in candidate can also reopen their own sessions on another device.
        var accountHash = AdminAuth.HashToken(bearer);
        await using (var owner = new NpgsqlCommand("""
            SELECT 1 FROM interview i
            JOIN app_session s ON s.user_id=i.owner_user_id
            JOIN app_user u ON u.id=s.user_id
            WHERE i.id=@id AND s.token_hash=@hash AND s.revoked_at IS NULL AND s.expires_at>now() AND u.is_active
            LIMIT 1
            """, connection))
        {
            owner.Parameters.AddWithValue("id", interviewId);
            owner.Parameters.AddWithValue("hash", accountHash);
            if (await owner.ExecuteScalarAsync(context.HttpContext.RequestAborted) is not null)
                return await next(context);
        }

        return Unauthorized();
    }

    private static IResult Unauthorized() => Results.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: "Unauthorized",
        detail: "A valid interview access token is required.");

    internal static bool TryDecodeToken(string? encoded, out byte[] token)
    {
        token = [];
        if (string.IsNullOrWhiteSpace(encoded) || encoded.Length > 64) return false;
        try
        {
            var base64 = encoded.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - base64.Length % 4) % 4), '=');
            var decoded = Convert.FromBase64String(base64);
            if (decoded.Length != 32) return false;
            token = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
