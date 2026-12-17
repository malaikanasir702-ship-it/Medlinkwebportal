using System;
using System.ComponentModel.DataAnnotations;

namespace MedLinkPortal.Models
{
    public class MessageViolationLog
    {
        public int Id { get; set; }

        [Required]
        public string SenderId { get; set; } = string.Empty;

        public string? ReceiverId { get; set; }

        public string AttemptedContent { get; set; } = string.Empty;

        public string ViolationReason { get; set; } = string.Empty;

        public string Channel { get; set; } = "Chat";

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public class AdminAuditLog
    {
        public int Id { get; set; }

        public string AdminUserId { get; set; } = string.Empty;

        public string AdminEmail { get; set; } = string.Empty;

        [Required]
        public string Action { get; set; } = string.Empty;

        public string TargetType { get; set; } = string.Empty;

        public string TargetId { get; set; } = string.Empty;

        public string Details { get; set; } = string.Empty;

        public string? IpAddress { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public class AdminAnnouncement
    {
        public int Id { get; set; }

        [Required]
        public string Title { get; set; } = string.Empty;

        [Required]
        public string Message { get; set; } = string.Empty;

        public string TargetAudience { get; set; } = "All"; // All, Doctors, Patients

        public string SentByEmail { get; set; } = string.Empty;

        public int RecipientCount { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}

