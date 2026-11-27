using InterviewForge.Application.Ai;
using InterviewForge.Domain.Rules;
using InterviewForge.Infrastructure.Ai;
using System.Net;
using System.Text;

namespace InterviewForge.Infrastructure.Tests;

public sealed class LlmProviderTests
{
    private sealed class StubLlm(string response) : ILlmClient
    {
        public object? Data { get; private set; }
        public Guid? InterviewId { get; private set; }
        public Guid? JobId { get; private set; }
        public Task<string> CompleteJsonAsync(string purpose, Guid? interviewId, Guid? jobId, string systemPrompt, object data, CancellationToken ct)
        { Data = data; InterviewId = interviewId; JobId = jobId; return Task.FromResult(response); }
    }

    [Fact]
    public async Task GeminiTransportUsesGenerateContentAndParsesStructuredOutput()
    {
        var handler = new CaptureHandler("""{"candidates":[{"content":{"parts":[{"text":"{\"ok\":true}"}]}}]}""");
        var options = new LlmOptions("https://example.test/v1beta/models/{model}:generateContent", "test-key", "gemini-test");
        var client = new GeminiLlmClient(new HttpClient(handler), options);
        var result = await client.CompleteJsonAsync("interview", Guid.NewGuid(), null, "system", new { value = "data" }, default);
        Assert.Equal("{\"ok\":true}", result);
        Assert.Contains("/models/gemini-test:generateContent", handler.Uri);
        Assert.Equal("test-key", handler.ApiKey);
        Assert.Contains("responseMimeType", handler.Body);
        Assert.Contains("systemInstruction", handler.Body);
    }

    private sealed class CaptureHandler(string response) : HttpMessageHandler
    {
        public string Uri { get; private set; } = "";
        public string ApiKey { get; private set; } = "";
        public string Body { get; private set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri!.ToString();
            ApiKey = request.Headers.GetValues("x-goog-api-key").Single();
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class RetryAfterHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (Calls == 1)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return Task.FromResult(limited);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"{\"ok\":true}"}}]}""", Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task GroqTransportRetriesRateLimitAndParsesJson()
    {
        var handler = new RetryAfterHandler();
        var client = new OpenAiCompatibleLlmClient(new HttpClient(handler), new LlmOptions(
            "https://example.test/v1/chat/completions", "test-key", "openai/gpt-oss-20b", "groq"));
        var result = await client.CompleteJsonAsync("interview", Guid.NewGuid(), null, "system", new { value = "data" }, default);
        Assert.Equal("{\"ok\":true}", result);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task InterviewProvider_RejectsCandidateInventedByModel()
    {
        var llm = new StubLlm("{\"criterionId\":\"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\",\"action\":\"new\",\"questionText\":\"Q?\"}");
        var provider = new LlmInterviewProvider(llm);
        var request = new QuestionRequest(Guid.NewGuid(), Guid.NewGuid(), "{}", [new CandidateView(Guid.NewGuid(), "new", Guid.NewGuid(), "criterion", 1, false, null)]);
        await Assert.ThrowsAsync<InvalidAiResponseException>(() => provider.GenerateQuestionAsync(request, default));
    }

    [Fact]
    public async Task RoutingProvider_ForwardsInterviewAndJobCorrelation()
    {
        var interviewId = Guid.NewGuid(); var jobId = Guid.NewGuid(); var answerId = Guid.NewGuid();
        var llm = new StubLlm("{\"covered\":true,\"reasoning\":\"evidence\"}");
        await new LlmInterviewProvider(llm).AssessRoutingAsync(new RoutingRequest(answerId, "Q", "A", "C")
        { InterviewId = interviewId, JobId = jobId }, default);
        Assert.Equal(interviewId, llm.InterviewId);
        Assert.Equal(jobId, llm.JobId);
    }

    [Fact]
    public async Task EvaluationProvider_ForwardsInterviewAndJobCorrelation()
    {
        var interviewId = Guid.NewGuid(); var jobId = Guid.NewGuid(); var criterionId = Guid.NewGuid();
        var response = $$"""{"results":[{"criterionId":"{{criterionId}}","coverageStatus":"revealed","s":1,"factualErrors":[],"fragments":["A"],"explanation":"ok"}]}""";
        var llm = new StubLlm(response);
        var request = new EvaluationRequest(Guid.NewGuid(), "Q", "A", [new EvalCriterionView(criterionId, Guid.NewGuid(), "S", "K", "Middle")])
        { InterviewId = interviewId, JobId = jobId };
        await new LlmEvaluationProvider(llm, "test").EvaluateAsync(request, default);
        Assert.Equal(interviewId, llm.InterviewId);
        Assert.Equal(jobId, llm.JobId);
    }

    [Fact]
    public async Task EvaluationProvider_RequiresExactlyOneResultPerCriterion()
    {
        var id = Guid.NewGuid();
        var llm = new StubLlm("{\"results\":[]}");
        var provider = new LlmEvaluationProvider(llm, "test");
        var request = new EvaluationRequest(Guid.NewGuid(), "Q", "A", [new EvalCriterionView(id, Guid.NewGuid(), "S", "K", "Middle")]);
        await Assert.ThrowsAsync<InvalidAiResponseException>(() => provider.EvaluateAsync(request, default));
    }

    [Fact]
    public async Task ReportProvider_RejectsEmptyNarrative()
    {
        var llm = new StubLlm("{\"text\":\"  \"}");
        var provider = new LlmReportProvider(llm);
        await Assert.ThrowsAsync<InvalidAiResponseException>(() => provider.BuildNarrativeAsync(new NarrativeRequest(Guid.NewGuid(), 1, "{}"), default));
    }
}
