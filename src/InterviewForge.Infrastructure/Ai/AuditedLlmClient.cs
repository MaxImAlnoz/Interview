using System.Diagnostics;
using System.Text.Json;
using InterviewForge.Application.Ai;
using Npgsql;

namespace InterviewForge.Infrastructure.Ai;

/// <summary>Audits every provider call. DB writes are short and never hold a transaction over the network call.</summary>
public sealed class AuditedLlmClient(NpgsqlDataSource db, ILlmClient transport, LlmOptions options) : ILlmClient
{
    public async Task<string> CompleteJsonAsync(string purpose, Guid? interviewId, Guid? jobId, string systemPrompt, object data, CancellationToken ct)
    {
        if (purpose is not ("routing" or "interview" or "evaluation" or "task_generation" or "report"))
            throw new ArgumentOutOfRangeException(nameof(purpose));
        var requestJson = JsonSerializer.Serialize(new { systemPrompt, data });
        Guid requestId;
        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO ai_request_log(job_id,interview_id,purpose,provider,model,prompt_version,status)
            VALUES (@job,@interview,@purpose,@provider,@model,@version,'running') RETURNING id
            """, conn))
        {
            cmd.Parameters.AddWithValue("job", (object?)jobId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("interview", (object?)interviewId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("purpose", purpose);
            cmd.Parameters.AddWithValue("provider", options.Provider);
            cmd.Parameters.AddWithValue("model", options.Model);
            var promptVersion = purpose == "evaluation"
                ? $"{options.PromptVersion}:{LlmEvaluationProvider.EvaluationPromptVersion}"
                : options.PromptVersion;
            cmd.Parameters.AddWithValue("version", promptVersion);
            requestId = (Guid)(await cmd.ExecuteScalarAsync(ct))!;
        }
        await SavePayloadAsync(requestId, requestJson, null, ct);
        var timer = Stopwatch.StartNew();
        try
        {
            var response = await transport.CompleteJsonAsync(purpose, interviewId, jobId, systemPrompt, data, ct);
            timer.Stop();
            await CompleteAsync(requestId, "succeeded", timer.ElapsedMilliseconds, null, ct);
            await SavePayloadAsync(requestId, requestJson, response, ct);
            return response;
        }
        catch (Exception ex)
        {
            timer.Stop();
            // Store a stable error category only; exception messages can contain user data or provider diagnostics.
            var code = ex is OperationCanceledException ? "cancelled"
                : ex is HttpRequestException { StatusCode: { } status } ? $"provider_http_{(int)status}"
                : ex is HttpRequestException ? "provider_http_error" : "provider_error";
            try { await CompleteAsync(requestId, "failed", timer.ElapsedMilliseconds, code, CancellationToken.None); }
            catch { /* Preserve the original provider exception; the log row remains running and is diagnosable. */ }
            throw;
        }
    }

    private async Task SavePayloadAsync(Guid id, string request, string? response, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO ai_request_payload(request_id,request,response) VALUES (@id,@request::jsonb,@response::jsonb)
            ON CONFLICT(request_id) DO UPDATE SET request=EXCLUDED.request,response=EXCLUDED.response
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("request", request);
        cmd.Parameters.AddWithValue("response", (object?)response ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task CompleteAsync(Guid id, string status, long duration, string? error, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("UPDATE ai_request_log SET status=@status,duration_ms=@duration,error_code=@error,completed_at=now() WHERE id=@id", conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("status", status);
        cmd.Parameters.AddWithValue("duration", (int)Math.Min(duration, int.MaxValue));
        cmd.Parameters.AddWithValue("error", (object?)error ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
