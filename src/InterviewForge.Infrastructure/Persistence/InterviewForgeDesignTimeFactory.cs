using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace InterviewForge.Infrastructure.Persistence;

public sealed class InterviewForgeDesignTimeFactory : IDesignTimeDbContextFactory<InterviewForgeDbContext>
{
    public InterviewForgeDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<InterviewForgeDbContext>()
            .UseNpgsql("Host=localhost;Database=interviewforge;Username=interviewforge;Password=design-time")
            .Options;
        return new InterviewForgeDbContext(options);
    }
}
