namespace BlotterSync.Models
{
    public class Announcement
    {
        public const string Draft = "Draft";
        public const string Reviewed = "Reviewed";
        public const string Published = "Published";

        public int Id { get; set; }
        public string? Stage { get; set; }
        public string? Severity { get; set; }
        public DateTime? ExpiresAtUtc { get; set; }
        public string Message { get; set; } = null!;
        public DateTime DatePosted { get; set; }
        public int PostedByOfficerId { get; set; }
        public bool IsActive { get; set; }
    }
}