using System.Text;
using System.Text.Json;
using System.Net;

namespace InterviewForge.Application.Ai;

public sealed record LlmOptions(string Endpoint, string ApiKey, string Model, string Provider = "gemini",
    string PromptVersion = "if-v1", int TimeoutSeconds = 120, double Temperature = 0.1, int MaxOutputTokens = 4096)
{
    public void Validate()
    {
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("LLM Endpoint должен быть абсолютным HTTP(S) URL");
        if (string.IsNullOrWhiteSpace(ApiKey)) throw new ArgumentException("LLM ApiKey не задан");
        if (string.IsNullOrWhiteSpace(Model) || string.IsNullOrWhiteSpace(PromptVersion)) throw new ArgumentException("LLM Model и PromptVersion обязательны");
        if (TimeoutSeconds is < 1 or > 600) throw new ArgumentOutOfRangeException(nameof(TimeoutSeconds));
        if (Temperature is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(Temperature));
        if (MaxOutputTokens is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(MaxOutputTokens));
    }
}

public interface ILlmClient
{
    Task<string> CompleteJsonAsync(string purpose, Guid? interviewId, Guid? jobId, string systemPrompt, object data, CancellationToken ct);
}

/// <summary>Gemini Developer API generateContent transport. Inputs are sent as JSON data, never interpolated into instructions.</summary>
public sealed class GeminiLlmClient(HttpClient http, LlmOptions options) : ILlmClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<string> CompleteJsonAsync(string purpose, Guid? interviewId, Guid? jobId, string systemPrompt, object data, CancellationToken ct)
    {
        options.Validate();
        var endpoint = options.Endpoint.Replace("{model}", Uri.EscapeDataString(options.Model), StringComparison.Ordinal);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("x-goog-api-key", options.ApiKey);
        request.Content = new StringContent(JsonSerializer.Serialize(new
        {
            systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
            contents = new[]
            {
                new { role = "user", parts = new[] { new { text = JsonSerializer.Serialize(data, JsonOptions) } } }
            }
            ,generationConfig = new
            {
                temperature = options.Temperature,
                maxOutputTokens = options.MaxOutputTokens,
                responseMimeType = "application/json"
            }
        }, JsonOptions), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"LLM provider returned {(int)response.StatusCode}", null, response.StatusCode);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var content = string.Concat(doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")
                .EnumerateArray().Where(p => p.TryGetProperty("text", out _)).Select(p => p.GetProperty("text").GetString()));
            if (string.IsNullOrWhiteSpace(content)) throw new JsonException("empty content");
            return content;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or IndexOutOfRangeException)
        { throw new InvalidAiResponseException("Gemini вернул ответ не в формате generateContent JSON"); }
    }
}

/// <summary>OpenAI-compatible chat completions transport used by Groq and compatible providers.</summary>
public sealed class OpenAiCompatibleLlmClient(HttpClient http, LlmOptions options) : ILlmClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim ProviderGate = new(1, 1);

    public async Task<string> CompleteJsonAsync(string purpose, Guid? interviewId, Guid? jobId, string systemPrompt, object data, CancellationToken ct)
    {
        options.Validate();
        var payload = JsonSerializer.Serialize(new
        {
            model = options.Model,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = JsonSerializer.Serialize(data, JsonOptions) }
            },
            temperature = options.Temperature,
            max_tokens = options.MaxOutputTokens,
            response_format = new { type = "json_object" }
        }, JsonOptions);

        await ProviderGate.WaitAsync(ct);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, options.Endpoint);
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", options.ApiKey);
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                HttpStatusCode status;
                string body;
                TimeSpan? retryAfter;
                using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    status = response.StatusCode;
                    body = await response.Content.ReadAsStringAsync(ct);
                    retryAfter = GetRetryAfter(response);
                }

                if ((int)status is >= 200 and < 300)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(body);
                        var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
                        if (string.IsNullOrWhiteSpace(content)) throw new JsonException("empty content");
                        return content;
                    }
                    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or IndexOutOfRangeException)
                    { throw new InvalidAiResponseException("OpenAI-compatible provider вернул ответ не в формате chat completions JSON"); }
                }

                if (attempt >= 4 || !IsTransient(status))
                    throw new HttpRequestException($"LLM provider returned {(int)status}", null, status);

                var delay = retryAfter ?? TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
                await Task.Delay(delay > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : delay, ct);
            }
        }
        finally { ProviderGate.Release(); }
    }

    private static bool IsTransient(HttpStatusCode status)
        => status is HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (header?.Date is { } date)
        {
            var delay = date - DateTimeOffset.UtcNow;
            return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
        }
        return null;
    }
}
