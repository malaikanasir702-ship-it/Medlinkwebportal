using System;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Services
{
    public static class SupportSchemaInitializer
    {
        public static async Task EnsureSupportSchemaAsync(ApplicationDbContext context)
        {
            await context.Database.ExecuteSqlRawAsync(@"
                CREATE TABLE IF NOT EXISTS ""SupportTickets"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""TicketNumber"" character varying(30) NOT NULL,
                    ""SubmittedByUserId"" text NOT NULL,
                    ""UserRole"" character varying(30) NOT NULL DEFAULT 'Patient',
                    ""Category"" character varying(50) NOT NULL DEFAULT 'Other',
                    ""SubCategory"" character varying(120),
                    ""Subject"" character varying(200) NOT NULL,
                    ""Description"" text NOT NULL,
                    ""Status"" character varying(30) NOT NULL DEFAULT 'Open',
                    ""Priority"" character varying(20) NOT NULL DEFAULT 'Low',
                    ""AssignedToAgentId"" text,
                    ""RelatedEntityType"" character varying(40),
                    ""RelatedEntityId"" integer,
                    ""SlaDeadline"" timestamp without time zone NOT NULL DEFAULT NOW(),
                    ""FirstResponseAt"" timestamp without time zone,
                    ""ResolvedAt"" timestamp without time zone,
                    ""ClosedAt"" timestamp without time zone,
                    ""SatisfactionRating"" integer,
                    ""SatisfactionComment"" text,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                    ""UpdatedAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                    ""IsEscalated"" boolean NOT NULL DEFAULT false,
                    ""EscalatedAt"" timestamp without time zone,
                    ""EscalatedReason"" text,
                    ""MergedIntoTicketId"" integer
                );

                CREATE TABLE IF NOT EXISTS ""SupportTicketReplies"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""TicketId"" integer NOT NULL,
                    ""SenderId"" text NOT NULL,
                    ""SenderRole"" character varying(20) NOT NULL DEFAULT 'User',
                    ""Message"" text NOT NULL,
                    ""IsInternal"" boolean NOT NULL DEFAULT false,
                    ""AttachmentUrl"" character varying(500),
                    ""AttachmentType"" character varying(30),
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                    ""IsEdited"" boolean NOT NULL DEFAULT false,
                    ""EditedAt"" timestamp without time zone
                );

                CREATE TABLE IF NOT EXISTS ""SupportAgentAuditLogs"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""AgentId"" text NOT NULL,
                    ""Action"" character varying(50) NOT NULL,
                    ""TicketId"" integer,
                    ""TargetUserId"" text,
                    ""OldValue"" text,
                    ""NewValue"" text,
                    ""Description"" text,
                    ""IpAddress"" character varying(64),
                    ""UserAgent"" character varying(512),
                    ""SessionId"" character varying(128),
                    ""Timestamp"" timestamp without time zone NOT NULL DEFAULT NOW(),
                    ""IsFlagged"" boolean NOT NULL DEFAULT false,
                    ""FlagReason"" text
                );

                CREATE TABLE IF NOT EXISTS ""SupportAgentSessions"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""AgentId"" text NOT NULL,
                    ""LoginAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                    ""LogoutAt"" timestamp without time zone,
                    ""LastActivityAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                    ""IpAddress"" character varying(64),
                    ""DeviceInfo"" character varying(512),
                    ""SessionToken"" character varying(128),
                    ""TicketsHandled"" integer NOT NULL DEFAULT 0,
                    ""TotalOnlineMin"" integer NOT NULL DEFAULT 0,
                    ""Status"" character varying(20) NOT NULL DEFAULT 'Online'
                );

                CREATE TABLE IF NOT EXISTS ""SupportAlerts"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""AlertType"" character varying(50) NOT NULL,
                    ""Severity"" character varying(20) NOT NULL DEFAULT 'Warning',
                    ""AgentId"" text,
                    ""TicketId"" integer,
                    ""Message"" text NOT NULL,
                    ""IsRead"" boolean NOT NULL DEFAULT false,
                    ""IsActedUpon"" boolean NOT NULL DEFAULT false,
                    ""AdminNote"" text,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT NOW()
                );

                CREATE TABLE IF NOT EXISTS ""SupportSLAConfigs"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""Priority"" character varying(20) NOT NULL,
                    ""FirstResponseMin"" integer NOT NULL,
                    ""ResolutionHours"" integer NOT NULL,
                    ""EscalationHours"" integer NOT NULL
                );

                CREATE TABLE IF NOT EXISTS ""SupportKnowledgeBase"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""Category"" character varying(60) NOT NULL,
                    ""Title"" character varying(200) NOT NULL,
                    ""Content"" text NOT NULL,
                    ""CreatedByAdminId"" text,
                    ""IsPublic"" boolean NOT NULL DEFAULT true,
                    ""Views"" integer NOT NULL DEFAULT 0,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                    ""UpdatedAt"" timestamp without time zone NOT NULL DEFAULT NOW()
                );

                CREATE TABLE IF NOT EXISTS ""SupportRefundLogs"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""TicketId"" integer NOT NULL,
                    ""AgentId"" text NOT NULL,
                    ""UserId"" text NOT NULL,
                    ""Amount"" numeric(18,2) NOT NULL,
                    ""Reason"" text NOT NULL,
                    ""OrderId"" integer,
                    ""AppointmentId"" integer,
                    ""Status"" character varying(30) NOT NULL DEFAULT 'Pending',
                    ""AdminApprovalRequired"" boolean NOT NULL DEFAULT false,
                    ""ApprovedByAdminId"" text,
                    ""ApprovedAt"" timestamp without time zone,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT NOW()
                );

                CREATE TABLE IF NOT EXISTS ""SupportAgentPermissions"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""AgentId"" text NOT NULL,
                    ""CanViewTickets"" boolean NOT NULL DEFAULT true,
                    ""CanReplyToUser"" boolean NOT NULL DEFAULT true,
                    ""CanChangeStatus"" boolean NOT NULL DEFAULT true,
                    ""CanAddInternalNotes"" boolean NOT NULL DEFAULT true,
                    ""CanEscalateToAdmin"" boolean NOT NULL DEFAULT true,
                    ""MaxRefundLimit"" numeric(18,2) NOT NULL DEFAULT 5000.00,
                    ""CanCancelOrders"" boolean NOT NULL DEFAULT false,
                    ""CanSuspendAccounts"" boolean NOT NULL DEFAULT false,
                    ""CanUnlockAccounts"" boolean NOT NULL DEFAULT false,
                    ""UpdatedAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                    ""UpdatedByAdminId"" text
                );
            ");

            if (!await context.SupportSLAConfigs.AnyAsync())
            {
                context.SupportSLAConfigs.AddRange(
                    new SupportSLAConfig { Priority = "Urgent", FirstResponseMin = 15, ResolutionHours = 4, EscalationHours = 2 },
                    new SupportSLAConfig { Priority = "High", FirstResponseMin = 60, ResolutionHours = 8, EscalationHours = 6 },
                    new SupportSLAConfig { Priority = "Medium", FirstResponseMin = 240, ResolutionHours = 24, EscalationHours = 20 },
                    new SupportSLAConfig { Priority = "Low", FirstResponseMin = 480, ResolutionHours = 72, EscalationHours = 48 }
                );
                await context.SaveChangesAsync();
            }

            if (!await context.SupportKnowledgeBase.AnyAsync())
            {
                context.SupportKnowledgeBase.AddRange(
                    new SupportKnowledgeBase
                    {
                        Category = "Payment",
                        Title = "How to handle duplicate or failed Stripe / Card payments",
                        Content = "1. Verify transaction in Admin Billing / WalletTransactions.\n2. Confirm whether Stripe PaymentIntent succeeded or failed.\n3. If amount was deducted twice, initiate a refund via the Action Panel (requires Admin approval above Rs. 3,000).",
                        IsPublic = false,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    },
                    new SupportKnowledgeBase
                    {
                        Category = "Order",
                        Title = "Wrong or missing medicine delivered in Pharmacy Order",
                        Content = "1. Ask the patient for an unboxing photo or prescription copy.\n2. Cross-check PharmacyOrderItems.\n3. Coordinate with the assigned Pharmacist and Rider, or initiate a partial/full refund.",
                        IsPublic = true,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    },
                    new SupportKnowledgeBase
                    {
                        Category = "Appointment",
                        Title = "Doctor did not join video consultation on time",
                        Content = "1. Check ConsultationRoom / Agora logs for the Appointment ID.\n2. If doctor was absent > 10 minutes, offer rescheduling or full wallet/card refund to the patient.",
                        IsPublic = true,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    },
                    new SupportKnowledgeBase
                    {
                        Category = "Account",
                        Title = "Two-Factor Authentication (2FA) & Account Recovery Protocol",
                        Content = "1. Never disable 2FA without verifying registered email & phone.\n2. For suspected account compromise, immediately set priority to Urgent, escalate to Admin, and lock the account if needed.",
                        IsPublic = false,
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow
                    }
                );
                await context.SaveChangesAsync();
            }
        }
    }
}

