using Npgsql;

public sealed record ReportFeedbackRequest(string Kind, string Message);

public static class ReportFeedbackEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/interviews/{id:guid}/report/feedback", SubmitAsync)
            .AddEndpointFilter<CandidateAuthFilter>();
    }

    private static async Task<IResult> SubmitAsync(Guid id, ReportFeedbackRequest request,
        HttpContext context, NpgsqlDataSource db, CancellationToken ct)
    {
        if (context.Items[AdminAuthFilter.SessionKey] is not AdminSession user)
            return Results.Problem(statusCode: 401, title: "Unauthorized");
        var kind = request.Kind?.Trim().ToLowerInvariant() ?? "";
        var message = request.Message?.Trim() ?? "";
        if (kind is not ("accurate" or "inaccurate" or "other") || message.Length > 2000)
            return Results.Problem(statusCode: 400, title: "Invalid feedback",
                detail: "Choose a feedback type and enter a comment of at most 2,000 characters.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO report_feedback(interview_id,user_id,kind,message)
            SELECT i.id,@user,@kind,@message FROM interview i
            WHERE i.id=@interview AND i.owner_user_id=@user AND i.status='completed'
            ON CONFLICT(interview_id,user_id) DO UPDATE SET kind=EXCLUDED.kind,message=EXCLUDED.message,created_at=now()
            RETURNING id,created_at
            """, conn);
        cmd.Parameters.AddWithValue("interview", id);
        cmd.Parameters.AddWithValue("user", user.UserId);
        cmd.Parameters.AddWithValue("kind", kind);
        cmd.Parameters.AddWithValue("message", message);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return Results.NotFound();
        return Results.Ok(new { id = reader.GetGuid(0), createdAt = reader.GetFieldValue<DateTimeOffset>(1) });
    }
}
