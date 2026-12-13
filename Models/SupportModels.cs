using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace MedLinkPortal.Models
{
    [Table("SupportTickets")]
    public class SupportTicket
    {
        [Key]
        public int Id { get; set; }

        [Required, StringLength(30)]
        public string TicketNumber { get; set; } = string.Empty; // TKT-2026-00001

        [Required]
        public string SubmittedByUserId { get; set; } = string.Empty;
        [ForeignKey("SubmittedByUserId")]
        public virtual ApplicationUser? SubmittedByUser { get; set; }

        [Required, StringLength(30)]
        public string UserRole { get; set; } = "Patient"; // Patient / Doctor / Pharmacist / LabAdmin

        [Required, StringLength(50)]
        public string Category { get; set; } = "Other"; // Payment / Order / Appointment / Technical / Doctor / Lab / Account / Other

        [StringLength(120)]
        public string? SubCategory { get; set; }

        [Required, StringLength(200)]
        public string Subject { get; set; } = string.Empty;

        [Required]
        public string Description { get; set; } = string.Empty;

        [Required, StringLength(30)]
        public string Status { get; set; } = "Open"; // Open / InProgress / Pending / Resolved / Closed

        [Required, StringLength(20)]
        public string Priority { get; set; } = "Low"; // Low / Medium / High / Urgent

        public string? AssignedToAgentId { get; set; }
        [ForeignKey("AssignedToAgentId")]
        public virtual ApplicationUser? AssignedToAgent { get; set; }

        [StringLength(40)]
        public string? RelatedEntityType { get; set; } // Order / Appointment / LabTest / null

        public int? RelatedEntityId { get; set; }

        public DateTime SlaDeadline { get; set; }
        public DateTime? FirstResponseAt { get; set; }
        public DateTime? ResolvedAt { get; set; }
        public DateTime? ClosedAt { get; set; }

        public int? SatisfactionRating { get; set; } // 1-5
        public string? SatisfactionComment { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public bool IsEscalated { get; set; } = false;
        public DateTime? EscalatedAt { get; set; }
        public string? EscalatedReason { get; set; }

        public int? MergedIntoTicketId { get; set; }

        public virtual ICollection<SupportTicketReply> Replies { get; set; } = new List<SupportTicketReply>();
    }

    [Table("SupportTicketReplies")]
    public class SupportTicketReply
    {
        [Key]
        public int Id { get; set; }

        public int TicketId { get; set; }
        [ForeignKey("TicketId")]
        public virtual SupportTicket? Ticket { get; set; }

        [Required]
        public string SenderId { get; set; } = string.Empty;
        [ForeignKey("SenderId")]
        public virtual ApplicationUser? Sender { get; set; }

        [Required, StringLength(20)]
        public string SenderRole { get; set; } = "User"; // Agent / User / Admin / System

        [Required]
        public string Message { get; set; } = string.Empty;

        public bool IsInternal { get; set; } = false; // true = only agents/admin see it

        [StringLength(500)]
        public string? AttachmentUrl { get; set; }

        [StringLength(30)]
        public string? AttachmentType { get; set; } // Image / PDF / Screenshot

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public bool IsEdited { get; set; } = false;
        public DateTime? EditedAt { get; set; }
    }

    [Table("SupportAgentAuditLogs")]
    public class SupportAgentAuditLog
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public string AgentId { get; set; } = string.Empty;
        [ForeignKey("AgentId")]
        public virtual ApplicationUser? Agent { get; set; }

        [Required, StringLength(50)]
        public string Action { get; set; } = string.Empty;

        public int? TicketId { get; set; }
        public string? TargetUserId { get; set; }

        public string? OldValue { get; set; }
        public string? NewValue { get; set; }
        public string? Description { get; set; }

        [StringLength(64)]
        public string? IpAddress { get; set; }

        [StringLength(512)]
        public string? UserAgent { get; set; }

        [StringLength(128)]
        public string? SessionId { get; set; }

        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        public bool IsFlagged { get; set; } = false;
        public string? FlagReason { get; set; }
    }

    [Table("SupportAgentSessions")]
    public class SupportAgentSession
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public string AgentId { get; set; } = string.Empty;
        [ForeignKey("AgentId")]
        public virtual ApplicationUser? Agent { get; set; }

        public DateTime LoginAt { get; set; } = DateTime.UtcNow;
        public DateTime? LogoutAt { get; set; }
        public DateTime LastActivityAt { get; set; } = DateTime.UtcNow;

        [StringLength(64)]
        public string? IpAddress { get; set; }

        [StringLength(512)]
        public string? DeviceInfo { get; set; }

        [StringLength(128)]
        public string? SessionToken { get; set; }

        public int TicketsHandled { get; set; } = 0;
        public int TotalOnlineMin { get; set; } = 0;

        [Required, StringLength(20)]
        public string Status { get; set; } = "Online"; // Online / Away / Busy / Offline

        [StringLength(200)]
        public string? CurrentRoute { get; set; }

        public int? CurrentTicketId { get; set; }

        public DateTime? MonitoringConsentAcceptedAt { get; set; }
    }

    [Table("SupportAlerts")]
    public class SupportAlert
    {
        [Key]
        public int Id { get; set; }

        [Required, StringLength(50)]
        public string AlertType { get; set; } = string.Empty;

        [Required, StringLength(20)]
        public string Severity { get; set; } = "Warning"; // Info / Warning / Critical

        public string? AgentId { get; set; }
        [ForeignKey("AgentId")]
        public virtual ApplicationUser? Agent { get; set; }

        public int? TicketId { get; set; }
        [ForeignKey("TicketId")]
        public virtual SupportTicket? Ticket { get; set; }

        [Required]
        public string Message { get; set; } = string.Empty;

        public bool IsRead { get; set; } = false;
        public bool IsActedUpon { get; set; } = false;
        public string? AdminNote { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("SupportSLAConfigs")]
    public class SupportSLAConfig
    {
        [Key]
        public int Id { get; set; }

        [Required, StringLength(20)]
        public string Priority { get; set; } = "Low"; // Urgent / High / Medium / Low

        public int FirstResponseMin { get; set; }
        public int ResolutionHours { get; set; }
        public int EscalationHours { get; set; }
    }

    [Table("SupportKnowledgeBase")]
    public class SupportKnowledgeBase
    {
        [Key]
        public int Id { get; set; }

        [Required, StringLength(60)]
        public string Category { get; set; } = "General";

        [Required, StringLength(200)]
        public string Title { get; set; } = string.Empty;

        [Required]
        public string Content { get; set; } = string.Empty;

        public string? CreatedByAdminId { get; set; }
        public bool IsPublic { get; set; } = true;
        public int Views { get; set; } = 0;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("SupportRefundLogs")]
    public class SupportRefundLog
    {
        [Key]
        public int Id { get; set; }

        public int TicketId { get; set; }
        [ForeignKey("TicketId")]
        public virtual SupportTicket? Ticket { get; set; }

        [Required]
        public string AgentId { get; set; } = string.Empty;
        [ForeignKey("AgentId")]
        public virtual ApplicationUser? Agent { get; set; }

        [Required]
        public string UserId { get; set; } = string.Empty;
        [ForeignKey("UserId")]
        public virtual ApplicationUser? User { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal Amount { get; set; }

        [Required]
        public string Reason { get; set; } = string.Empty;

        public int? OrderId { get; set; }
        public int? AppointmentId { get; set; }

        [Required, StringLength(30)]
        public string Status { get; set; } = "Pending"; // Pending / Approved / Rejected / Processed

        public bool AdminApprovalRequired { get; set; } = false;
        public string? ApprovedByAdminId { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    [Table("SupportAgentPermissions")]
    public class SupportAgentPermission
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public string AgentId { get; set; } = string.Empty;
        [ForeignKey("AgentId")]
        public virtual ApplicationUser? Agent { get; set; }

        public bool CanViewTickets { get; set; } = true;
        public bool CanReplyToUser { get; set; } = true;
        public bool CanChangeStatus { get; set; } = true;
        public bool CanAddInternalNotes { get; set; } = true;
        public bool CanEscalateToAdmin { get; set; } = true;

        [Column(TypeName = "decimal(18,2)")]
        public decimal MaxRefundLimit { get; set; } = 5000.00m;

        public bool CanCancelOrders { get; set; } = false;
        public bool CanSuspendAccounts { get; set; } = false;
        public bool CanUnlockAccounts { get; set; } = false;
        public bool CanViewSensitiveMedicalInfo { get; set; } = false;
        public bool CanManageAppointments { get; set; } = true;
        public bool CanViewPayments { get; set; } = true;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public string? UpdatedByAdminId { get; set; }
    }

    [Table("SupportPermissionChangeLogs")]
    public class SupportPermissionChangeLog
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public string AgentId { get; set; } = string.Empty;
        [ForeignKey("AgentId")]
        public virtual ApplicationUser? Agent { get; set; }

        [Required]
        public string ChangedByAdminId { get; set; } = string.Empty;
        [ForeignKey("ChangedByAdminId")]
        public virtual ApplicationUser? ChangedByAdmin { get; set; }

        [Required, StringLength(100)]
        public string PermissionName { get; set; } = string.Empty;

        [StringLength(100)]
        public string? OldValue { get; set; }

        [StringLength(100)]
        public string? NewValue { get; set; }

        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }

    [Table("SupportAdminActionRequests")]
    public class SupportAdminActionRequest
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public string AgentId { get; set; } = string.Empty;
        [ForeignKey("AgentId")]
        public virtual ApplicationUser? Agent { get; set; }

        [Required, StringLength(60)]
        public string ActionType { get; set; } = string.Empty; // MEDICAL_RECORD_ACCESS / SUSPEND_ACCOUNT / UNLOCK_ACCOUNT / CANCEL_ORDER / DOCTOR_UNAVAILABLE_REASSIGN

        public string? TargetUserId { get; set; }
        [ForeignKey("TargetUserId")]
        public virtual ApplicationUser? TargetUser { get; set; }

        public int? RelatedEntityId { get; set; }

        [Required]
        public string Reason { get; set; } = string.Empty;

        [Required, StringLength(30)]
        public string Status { get; set; } = "Pending"; // Pending / Approved / Rejected

        public string? ReviewedByAdminId { get; set; }
        public string? AdminNote { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? ReviewedAt { get; set; }
    }

    [Table("SupportLoginAttempts")]
    public class SupportLoginAttempt
    {
        [Key]
        public int Id { get; set; }

        [Required, StringLength(256)]
        public string Email { get; set; } = string.Empty;

        public string? UserId { get; set; }

        [StringLength(64)]
        public string? IpAddress { get; set; }

        [StringLength(512)]
        public string? UserAgent { get; set; }

        public bool IsSuccess { get; set; }

        [StringLength(200)]
        public string? FailureReason { get; set; }

        public bool IsSuspicious { get; set; } = false;

        [StringLength(300)]
        public string? SuspiciousReason { get; set; }

        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }
}

