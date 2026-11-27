using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace InterviewForge.Infrastructure.Persistence;

public class InterviewForgeDbContext : DbContext
{
    public InterviewForgeDbContext(DbContextOptions<InterviewForgeDbContext> options) : base(options) { }

    public DbSet<TestProfile> TestProfiles => Set<TestProfile>();
    public DbSet<Technology> Technologys => Set<Technology>();
    public DbSet<ProfileTechnology> ProfileTechnologys => Set<ProfileTechnology>();
    public DbSet<Competency> Competencys => Set<Competency>();
    public DbSet<Criterion> Criterions => Set<Criterion>();
    public DbSet<CriterionVersion> CriterionVersions => Set<CriterionVersion>();
    public DbSet<CriterionReview> CriterionReviews => Set<CriterionReview>();
    public DbSet<Interview> Interviews => Set<Interview>();
    public DbSet<Turn> Turns => Set<Turn>();
    public DbSet<TurnCriterion> TurnCriterions => Set<TurnCriterion>();
    public DbSet<Answer> Answers => Set<Answer>();
    public DbSet<InterviewEvent> InterviewEvents => Set<InterviewEvent>();
    public DbSet<InterviewCriterionCoverage> InterviewCriterionCoverages => Set<InterviewCriterionCoverage>();
    public DbSet<RoutingAssessment> RoutingAssessments => Set<RoutingAssessment>();
    public DbSet<EvaluationResult> EvaluationResults => Set<EvaluationResult>();
    public DbSet<EvaluationError> EvaluationErrors => Set<EvaluationError>();
    public DbSet<EvidenceEvent> EvidenceEvents => Set<EvidenceEvent>();
    public DbSet<UserCompetency> UserCompetencys => Set<UserCompetency>();
    public DbSet<CompetencyMasteryCache> CompetencyMasteryCaches => Set<CompetencyMasteryCache>();
    public DbSet<BackgroundJob> BackgroundJobs => Set<BackgroundJob>();
    public DbSet<AiRequestLog> AiRequestLogs => Set<AiRequestLog>();
    public DbSet<AiRequestPayload> AiRequestPayloads => Set<AiRequestPayload>();
    public DbSet<InterviewReport> InterviewReports => Set<InterviewReport>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(InterviewForgeDbContext).Assembly);
    }
}
