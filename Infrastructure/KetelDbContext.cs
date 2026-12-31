using Microsoft.EntityFrameworkCore;

public sealed class KetelDbContext(DbContextOptions<KetelDbContext> options) : DbContext(options)
{
    public DbSet<AppStateRecord> AppState => Set<AppStateRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppStateRecord>(entity =>
        {
            entity.ToTable("PrototypeState");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Json).HasColumnType("nvarchar(max)").IsRequired();
            entity.Property(x => x.UpdatedAt).HasColumnType("datetime2");
        });
    }
}

public sealed class AppStateRecord
{
    public int Id { get; set; }
    public string Json { get; set; } = "{}";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed record PrototypeSnapshot(
    UserState[] Users, Course[] Courses, Assignment[] Assignments, ProblemState[] Problems,
    SubmissionState[] Submissions, AcademicState[] AcademicRequests, CodeReview[] CodeReviews, NotificationItem[] Notifications,
    AuditLog[] AuditLogs, int NextSubmissionId, int NextProblemId, int NextCourseId,
    int NextAssignmentId, int NextRequestId, int NextReviewId);
public sealed record UserState(string Id, string Name, string Email, string Role, bool IsActive, string PasswordHash);
public sealed record ProblemState(int Id, string Title, string Difficulty, string Description, string Input, string Output, TestCase[] Tests, string CreatedById, bool IsPublic, string[]? Tags = null, string[]? AllowedLanguages = null, int TimeLimitMs = 2000, int MemoryLimitMb = 256);
public sealed record SubmissionState(int Id, string StudentId, string StudentName, int CourseId, int ProblemId, string ProblemTitle, string Language, string Code, int? AssignmentId, string Status, int Passed, int Total, int Score, long RuntimeMs, string? Message, DateTime SubmittedAt);
public sealed record AcademicState(int Id, string Kind, string Text, string RequesterId, string RequesterName, int? SubmissionId, int? ProblemId, int CourseId, string Status, string? Response, string? ReviewerName, DateTime CreatedAt, int? CorrectedScore = null);
