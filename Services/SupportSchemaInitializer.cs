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

                ALTER TABLE ""SupportAgentSessions"" ADD COLUMN IF NOT EXISTS ""CurrentRoute"" character varying(200);
                ALTER TABLE ""SupportAgentSessions"" ADD COLUMN IF NOT EXISTS ""CurrentTicketId"" integer;
                ALTER TABLE ""SupportAgentSessions"" ADD COLUMN IF NOT EXISTS ""MonitoringConsentAcceptedAt"" timestamp without time zone;

                ALTER TABLE ""SupportAgentPermissions"" ADD COLUMN IF NOT EXISTS ""CanViewSensitiveMedicalInfo"" boolean NOT NULL DEFAULT false;
                ALTER TABLE ""SupportAgentPermissions"" ADD COLUMN IF NOT EXISTS ""CanManageAppointments"" boolean NOT NULL DEFAULT true;
                ALTER TABLE ""SupportAgentPermissions"" ADD COLUMN IF NOT EXISTS ""CanViewPayments"" boolean NOT NULL DEFAULT true;

                CREATE TABLE IF NOT EXISTS ""SupportPermissionChangeLogs"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""AgentId"" text NOT NULL,
                    ""ChangedByAdminId"" text NOT NULL,
                    ""PermissionName"" character varying(100) NOT NULL,
                    ""OldValue"" character varying(100),
                    ""NewValue"" character varying(100),
                    ""Timestamp"" timestamp without time zone NOT NULL DEFAULT NOW()
                );

                CREATE TABLE IF NOT EXISTS ""SupportAdminActionRequests"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""AgentId"" text NOT NULL,
                    ""ActionType"" character varying(60) NOT NULL,
                    ""TargetUserId"" text,
                    ""RelatedEntityId"" integer,
                    ""Reason"" text NOT NULL,
                    ""Status"" character varying(30) NOT NULL DEFAULT 'Pending',
                    ""ReviewedByAdminId"" text,
                    ""AdminNote"" text,
                    ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                    ""ReviewedAt"" timestamp without time zone
                );

                CREATE TABLE IF NOT EXISTS ""SupportLoginAttempts"" (
                    ""Id"" SERIAL PRIMARY KEY,
                    ""Email"" character varying(256) NOT NULL,
                    ""UserId"" text,
                    ""IpAddress"" character varying(64),
                    ""UserAgent"" character varying(512),
                    ""IsSuccess"" boolean NOT NULL DEFAULT false,
                    ""FailureReason"" character varying(200),
                    ""IsSuspicious"" boolean NOT NULL DEFAULT false,
                    ""SuspiciousReason"" character varying(300),
                    ""Timestamp"" timestamp without time zone NOT NULL DEFAULT NOW()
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
            var requiredArticles = new[]
            {
                new SupportKnowledgeBase
                {
                    Category = "Appointment",
                    Title = "How to Book Appointment",
                    Content = "1. Open MedLink App or Web Portal -> Doctors.\n2. Filter by Specialty, City, or Availability.\n3. Select Doctor, choose Video or Clinic Consultation, pick an available date & time slot.\n4. Confirm booking and complete payment via Stripe/Card or Wallet.\n5. Appointment confirmation & reminder will be sent via notification and email.",
                    IsPublic = true
                },
                new SupportKnowledgeBase
                {
                    Category = "Technical",
                    Title = "How to Join Video Consultation",
                    Content = "1. Log in 5 minutes before your scheduled appointment time.\n2. Go to My Appointments -> Select Confirmed Appointment -> Click 'Join Consultation'.\n3. Allow Camera and Microphone permissions in your browser/app.\n4. If video fails: check internet speed, refresh browser, or test audio/video permissions. Contact Support if doctor hasn't joined after 5 minutes.",
                    IsPublic = true
                },
                new SupportKnowledgeBase
                {
                    Category = "Medical",
                    Title = "How to Download Prescription",
                    Content = "1. Go to Patient Dashboard -> Prescriptions (or Appointment History).\n2. Open the completed consultation.\n3. Click 'Download PDF' or 'View Digital Prescription'.\n4. You can also directly click 'Order Medicines' from the prescription.",
                    IsPublic = true
                },
                new SupportKnowledgeBase
                {
                    Category = "Order",
                    Title = "How to Order Medicine",
                    Content = "1. Open Pharmacy from the MedLink menu.\n2. Upload your prescription or select medicines from your digital prescription.\n3. Confirm delivery address and phone number.\n4. Choose payment method (Card/Stripe or Cash on Delivery) and place order.\n5. Track live rider delivery in Orders.",
                    IsPublic = true
                },
                new SupportKnowledgeBase
                {
                    Category = "Lab",
                    Title = "How to Book Lab Test",
                    Content = "1. Go to Lab & Diagnostics -> Browse Tests or Packages.\n2. Select a certified laboratory and choose Home Sample Collection or Lab Visit.\n3. Pick date/time slot and complete payment.\n4. Digital lab reports will appear in your Health Records once processed.",
                    IsPublic = true
                },
                new SupportKnowledgeBase
                {
                    Category = "Account",
                    Title = "How to Reset Password",
                    Content = "1. Click 'Forgot Password' on the Login screen.\n2. Enter your registered email address.\n3. Open the reset link sent to your email (check Spam/Junk if not in Inbox).\n4. Set a strong new password (8+ chars, uppercase, number, symbol) and log in.",
                    IsPublic = true
                },
                new SupportKnowledgeBase
                {
                    Category = "Payment",
                    Title = "Refund Policy",
                    Content = "1. Full refund if Doctor cancels or fails to join within 15 minutes of scheduled time.\n2. Full refund if Patient cancels at least 2 hours before appointment.\n3. Duplicate or failed-but-charged transactions are refunded within 3-5 business days after Admin verification.\n4. Note: All refund requests submitted by Customer Care require Admin approval.",
                    IsPublic = true
                },
                new SupportKnowledgeBase
                {
                    Category = "FAQ",
                    Title = "Frequently Asked Questions",
                    Content = "Q: Can I reschedule my appointment?\nA: Yes, up to 1 hour before the slot via My Appointments or by contacting Customer Care.\n\nQ: Are my medical records private?\nA: Yes, medical records are encrypted and only visible to your treating doctor and authorized personnel.\n\nQ: What if I have a medical emergency?\nA: Use the Emergency / Triage button or call local emergency services (1122 / 115) immediately.",
                    IsPublic = true
                }
            };

            foreach (var art in requiredArticles)
            {
                if (!await context.SupportKnowledgeBase.AnyAsync(k => k.Title == art.Title))
                {
                    art.CreatedAt = DateTime.UtcNow;
                    art.UpdatedAt = DateTime.UtcNow;
                    context.SupportKnowledgeBase.Add(art);
                }
            }
            await context.SaveChangesAsync();
        }
    }
}

