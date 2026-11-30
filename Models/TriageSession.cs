using System;
using System.ComponentModel.DataAnnotations.Schema;

namespace MedLinkPortal.Models
{
    public class TriageSession
    {
        public int Id { get; set; }

        public int TriageRequestId { get; set; }
        public TriageRequest? TriageRequest { get; set; }

        public string DoctorUserId { get; set; } = string.Empty;
        public string PatientUserId { get; set; } = string.Empty;

        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime? EndedAt { get; set; }
        public int DurationMinutes { get; set; } = 0;

        [Column(TypeName = "decimal(18,2)")]
        public decimal TotalRevenue { get; set; } = 499;

        [Column(TypeName = "decimal(18,2)")]
        public decimal DoctorShare { get; set; } = 299.40m;

        [Column(TypeName = "decimal(18,2)")]
        public decimal PlatformShare { get; set; } = 199.60m;

        public bool DoctorPaid { get; set; } = false;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
