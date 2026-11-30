using System;
using MedLinkPortal.Models;

namespace MedLinkPortal.Areas.Admin.Models
{
    public class TriageRequestAdminViewModel
    {
        public int Id { get; set; }
        public string SessionId { get; set; } = string.Empty;

        // Patient info
        public string PatientUserId { get; set; } = string.Empty;
        public string PatientName { get; set; } = "Unknown Patient";
        public string PatientEmail { get; set; } = string.Empty;

        // Doctor info
        public int? AssignedDoctorId { get; set; }
        public string? AssignedDoctorUserId { get; set; }
        public string DoctorName { get; set; } = "Unassigned";
        public string DoctorSpecialty { get; set; } = string.Empty;

        // Clinical info
        public string Symptoms { get; set; } = string.Empty;
        public string SymptomDuration { get; set; } = string.Empty;
        public int Intensity { get; set; }
        public string Priority { get; set; } = string.Empty;
        public string Specialty { get; set; } = string.Empty;

        // Status & timing
        public TriageStatus Status { get; set; }
        public int EscalationCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? AssignedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        public DateTime? SessionStartedAt { get; set; }
        public DateTime? SessionEndedAt { get; set; }

        // Duration
        public int? DurationMinutes { get; set; }
        public string DurationDisplay { get; set; } = "—";
        public bool IsOngoing { get; set; }

        // Revenue
        public decimal RevenueAmount { get; set; }
        public bool HasSession { get; set; }
    }

    public class TriageSessionAdminViewModel
    {
        public int Id { get; set; }
        public string SessionId { get; set; } = string.Empty;

        public string PatientName { get; set; } = "Unknown Patient";
        public string PatientEmail { get; set; } = string.Empty;

        public string DoctorName { get; set; } = "Unknown Doctor";
        public string DoctorSpecialty { get; set; } = string.Empty;

        public string Symptoms { get; set; } = string.Empty;
        public string Priority { get; set; } = string.Empty;

        public DateTime StartedAt { get; set; }
        public DateTime? EndedAt { get; set; }
        public int DurationMinutes { get; set; }
        public string DurationDisplay { get; set; } = "0 min";

        public decimal TotalRevenue { get; set; }
        public decimal DoctorShare { get; set; }
        public decimal PlatformShare { get; set; }
        public bool DoctorPaid { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}

