using InterviewForge.Infrastructure.Queue;

namespace InterviewForge.Infrastructure.Tests;

public sealed class SseRestartTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(7, true)]
    public void RestartSignal_IsDerivedFromNewLease(long leaseToken, bool expected)
    {
        var job = new ClaimedJob(
            Guid.NewGuid(),
            "generate_turn",
            "{}",
            "running",
            0,
            5,
            leaseToken,
            Guid.NewGuid());

        Assert.Equal(expected, job.IsRetry);
    }
}
