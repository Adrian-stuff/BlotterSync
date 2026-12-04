using System.ComponentModel.DataAnnotations;

namespace BlotterSync.DTOs;

public sealed record AnnouncementDraftDTO(
    [Required, StringLength(500)] string Message,
    [Required, RegularExpression("^(Info|Warning|Critical)$")] string Severity,
    [Required] DateTimeOffset? ExpiresAtUtc);

public sealed record PublicAnnouncementDTO(string Message, DateTime DatePosted, string Severity, DateTime? ExpiresAtUtc);
