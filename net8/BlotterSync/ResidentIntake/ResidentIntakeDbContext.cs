using Microsoft.EntityFrameworkCore;

namespace BlotterSync.ResidentIntake;

public sealed class ResidentProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = null!;
    public string FirstName { get; set; } = null!;
    public string LastName { get; set; } = null!;
    public string Address { get; set; } = null!;
    public string? ContactNumber { get; set; }
    public string PasswordHash { get; set; } = null!;
    public DateTime? VerifiedAtUtc { get; set; }
}

public sealed class ResidentIncidentReport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ResidentProfileId { get; set; }
    public DateTime IncidentDateUtc { get; set; }
    public DateTime SubmittedAtUtc { get; set; }
    public string Location { get; set; } = null!;
    public string Narrative { get; set; } = null!;
    public ResidentIntakeReview? Review { get; set; }
}

public sealed class ResidentIntakeReview
{
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";

    public Guid ReportId { get; set; }
    public string Decision { get; set; } = null!;
    public int? CategoryId { get; set; }
    public int ReviewerOfficerId { get; set; }
    public DateTimeOffset ReviewedAtUtc { get; set; }
}

public sealed class ResidentIntakeDbContext(DbContextOptions<ResidentIntakeDbContext> options) : DbContext(options)
{
    public DbSet<ResidentProfile> ResidentProfiles => Set<ResidentProfile>();
    public DbSet<ResidentIncidentReport> ResidentIncidentReports => Set<ResidentIncidentReport>();

    public DbSet<ResidentIntakeReview> ResidentIntakeReviews => Set<ResidentIntakeReview>();

    public async Task InitializeAsync()
    {
        await Database.EnsureCreatedAsync();
        // EnsureCreated does not add tables to an existing resident intake database.
        await Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "ResidentIntakeReviews" (
                "ReportId" TEXT NOT NULL CONSTRAINT "PK_ResidentIntakeReviews" PRIMARY KEY,
                "Decision" TEXT NOT NULL,
                "CategoryId" INTEGER NULL,
                "ReviewerOfficerId" INTEGER NOT NULL,
                "ReviewedAtUtc" TEXT NOT NULL,
                CONSTRAINT "FK_ResidentIntakeReviews_ResidentIncidentReports_ReportId"
                    FOREIGN KEY ("ReportId") REFERENCES "ResidentIncidentReports" ("Id") ON DELETE RESTRICT
            );
            """);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ResidentProfile>().HasIndex(profile => profile.Username).IsUnique();
        modelBuilder.Entity<ResidentIncidentReport>().HasOne<ResidentProfile>().WithMany()
            .HasForeignKey(report => report.ResidentProfileId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ResidentIntakeReview>().HasKey(review => review.ReportId);
        modelBuilder.Entity<ResidentIncidentReport>().HasOne(report => report.Review).WithOne()
            .HasForeignKey<ResidentIntakeReview>(review => review.ReportId).OnDelete(DeleteBehavior.Restrict);
    }
}
