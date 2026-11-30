using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace MedLinkPortal.Models
{
    public enum TriageStatus
    {
        Pending,
        DoctorAssigned,
        Escalated,
        NoDoctorAvailable,
        Completed,
        Expired,
        Cancelled
    }

    public class TriageRequest
    {
        public int Id { get; set; }

        [Required]
        public string SessionId { get; set; } = string.Empty;

        [Required]
        public string PatientUserId { get; set; } = string.Empty;

        [ForeignKey("PatientUserId")]
        public ApplicationUser? Patient { get; set; }

        public string Symptoms { get; set; } = string.Empty;
        public string Duration { get; set; } = string.Empty;
        public int Intensity { get; set; }
        public string Priority { get; set; } = string.Empty;
        public string Specialty { get; set; } = string.Empty;

        public TriageStatus Status { get; set; } = TriageStatus.Pending;

        public int? AssignedDoctorId { get; set; }
        public string? AssignedDoctorUserId { get; set; }

        public DateTime? AssignedAt { get; set; }

        // Deadline by which the assigned doctor must accept
        public DateTime? DoctorResponseDeadline { get; set; }

        // JSON array of doctor IDs already tried (e.g. "[101,102]")
        public string TriedDoctorIds { get; set; } = "[]";

        public int EscalationCount { get; set; } = 0;

        public bool NotifyWhenOnline { get; set; } = false;

        public DateTime? CompletedAt { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal RevenueAmount { get; set; } = 0;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Navigation
        public TriageSession? Session { get; set; }
    }
}
