using Npgsql;

public sealed record UpdateCandidateProfileRequest(string DisplayName);

public static class AccountEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var account = api.MapGroup("/account").AddEndpointFilter<CandidateAuthFilter>();
        account.MapGet("/me", GetProfileAsync);
        account.MapPut("/me", UpdateProfileAsync);
    }

    private static async Task<IResult> GetProfileAsync(HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession user)
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT u.id,u.email,u.display_name,u.created_at,
              (SELECT count(*)::int FROM interview i WHERE i.owner_user_id=u.id)
            FROM app_user u WHERE u.id=@user
            """, conn);
        cmd.Parameters.AddWithValue("user", user.UserId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return Results.NotFound();
        return Results.Ok(new
        {
            id = reader.GetGuid(0), email = reader.GetString(1), displayName = reader.GetString(2),
            createdAt = reader.GetFieldValue<DateTimeOffset>(3), interviewsCount = reader.GetInt32(4)
        });
    }

    private static async Task<IResult> UpdateProfileAsync(UpdateCandidateProfileRequest request, HttpContext context,
        NpgsqlDataSource db, CancellationToken ct)
    {
        if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession user)
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized);
        var name = request.DisplayName?.Trim() ?? "";
        if (name.Length is < 2 or > 120)
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid display name",
                detail: "Имя должно содержать от 2 до 120 символов.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE app_user SET display_name=@name,updated_at=now()
            WHERE id=@user AND is_active
            RETURNING id,email,display_name
            """, conn);
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.AddWithValue("user", user.UserId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return Results.NotFound();
        return Results.Ok(new { id = reader.GetGuid(0), email = reader.GetString(1), displayName = reader.GetString(2) });
    }
}
