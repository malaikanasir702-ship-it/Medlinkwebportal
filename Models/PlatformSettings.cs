using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace MedLinkPortal.Models
{
    [Table("PlatformSettings")]
    public class PlatformSettings
    {
        [Key]
        public int Id { get; set; } = 1;

        [Range(0, 100)]
        [Column(TypeName = "decimal(5,2)")]
        public decimal ConsultationCommissionPercent { get; set; } = 15.00m;

        [Range(0, 100)]
        [Column(TypeName = "decimal(5,2)")]
        public decimal TriageCommissionPercent { get; set; } = 40.00m;

        [Range(0, 1000000)]
        [Column(TypeName = "decimal(18,2)")]
        public decimal TriageSessionFee { get; set; } = 499.00m;

        [Range(0, 100)]
        [Column(TypeName = "decimal(5,2)")]
        public decimal LabCommissionPercent { get; set; } = 10.00m;

        [Range(0, 100)]
        [Column(TypeName = "decimal(5,2)")]
        public decimal PharmacyCommissionPercent { get; set; } = 10.00m;

        [Range(0, 100)]
        [Column(TypeName = "decimal(5,2)")]
        public decimal WithdrawalFeePercent { get; set; } = 2.00m;

        [Range(0, 100)]
        [Column(TypeName = "decimal(5,2)")]
        public decimal TourismCommissionPercent { get; set; } = 10.00m;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        [StringLength(256)]
        public string? UpdatedBy { get; set; }

        // --- Company Kill Switches & Feature Flags ---
        public bool MaintenanceMode { get; set; } = false;

        [StringLength(500)]
        public string? MaintenanceMessage { get; set; } = "MedLink is undergoing scheduled maintenance. Please try again shortly.";

        public bool AiDoctorEnabled { get; set; } = true;
        public bool VideoConsultationsEnabled { get; set; } = true;
        public bool PharmacyCheckoutEnabled { get; set; } = true;
        public bool LabBookingsEnabled { get; set; } = true;
        public bool RegistrationsEnabled { get; set; } = true;

        // --- Operational SLA & Risk Thresholds ---
        [Column(TypeName = "decimal(18,2)")]
        public decimal RiderCodLimitPkr { get; set; } = 25000.00m;

        public int PharmacySlaMinutes { get; set; } = 15;
        public int LabSlaHours { get; set; } = 24;
    }
}

