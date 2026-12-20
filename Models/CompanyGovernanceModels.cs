using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace MedLinkPortal.Models
{
    [Table("PartnerPayouts")]
    public class PartnerPayout
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(40)]
        public string PartnerType { get; set; } = "Pharmacy"; // Pharmacy, Laboratory, Rider

        [Required]
        [StringLength(128)]
        public string PartnerId { get; set; } = string.Empty; // UserId or EntityId

        [Required]
        [StringLength(200)]
        public string PartnerName { get; set; } = string.Empty;

        [Column(TypeName = "decimal(18,2)")]
        public decimal Amount { get; set; }

        [Required]
        [StringLength(40)]
        public string Type { get; set; } = "Payout"; // Payout, CodSettlement, Adjustment

        [StringLength(120)]
        public string? ReferenceNumber { get; set; }

        [StringLength(500)]
        public string? Notes { get; set; }

        [StringLength(256)]
        public string? CreatedByAdminEmail { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("SurveillanceAlerts")]
    public class SurveillanceAlert
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(50)]
        public string Category { get; set; } = "SLA_BREACH"; // AI_SAFETY, PRESCRIPTION_RISK, FRAUD_LEAKAGE, SLA_BREACH, PHI_ANOMALY

        [Required]
        [StringLength(20)]
        public string Severity { get; set; } = "High"; // Critical, High, Medium

        [Required]
        [StringLength(200)]
        public string Title { get; set; } = string.Empty;

        [StringLength(1000)]
        public string Description { get; set; } = string.Empty;

        [StringLength(60)]
        public string? TargetType { get; set; }

        [StringLength(128)]
        public string? TargetId { get; set; }

        [Required]
        [StringLength(30)]
        public string Status { get; set; } = "Open"; // Open, Resolved, Dismissed

        [StringLength(500)]
        public string? AdminNote { get; set; }

        [StringLength(256)]
        public string? ResolvedBy { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? ResolvedAt { get; set; }
    }

    [Table("AdminSessionRecords")]
    public class AdminSessionRecord
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(128)]
        public string AdminUserId { get; set; } = string.Empty;

        [StringLength(256)]
        public string AdminEmail { get; set; } = string.Empty;

        [StringLength(64)]
        public string IpAddress { get; set; } = "Unknown";

        [StringLength(300)]
        public string UserAgent { get; set; } = "Unknown";

        [StringLength(120)]
        public string DeviceSummary { get; set; } = "Web Browser";

        public bool IsRevoked { get; set; } = false;
        public DateTime LoginAt { get; set; } = DateTime.UtcNow;
        public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    }
}

