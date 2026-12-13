using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MedLinkPortal.Hubs;
using MedLinkPortal.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Services
{
    public class SupportTicketService
    {
        private readonly ApplicationDbContext _context;
        private readonly SupportSLAService _slaService;
        private readonly SupportAlertService _alertService;
        private readonly SupportAuditService _auditService;
        private readonly IHubContext<SupportHub> _hubContext;

        public SupportTicketService(
            ApplicationDbContext context,
            SupportSLAService slaService,
            SupportAlertService alertService,
            SupportAuditService auditService,
            IHubContext<SupportHub> hubContext)
        {
            _context = context;
            _slaService = slaService;
            _alertService = alertService;
            _auditService = auditService;
            _hubContext = hubContext;
        }

        public async Task<SupportAgentPermission> GetOrCreateAgentPermissionAsync(string agentId)
        {
            var perm = await _context.SupportAgentPermissions.FirstOrDefaultAsync(p => p.AgentId == agentId);
            if (perm != null) return perm;

            perm = new SupportAgentPermission
            {
                AgentId = agentId,
                CanViewTickets = true,
                CanReplyToUser = true,
                CanChangeStatus = true,
                CanAddInternalNotes = true,
                CanEscalateToAdmin = true,
                MaxRefundLimit = 5000.00m,
                CanCancelOrders = false,
                CanSuspendAccounts = false,
                CanUnlockAccounts = false,
                UpdatedAt = DateTime.UtcNow
            };
            _context.SupportAgentPermissions.Add(perm);
            await _context.SaveChangesAsync();
            return perm;
        }

        public async Task<SupportTicket> CreateTicketAsync(
            string userId,
            string userRole,
            string category,
            string? subCategory,
            string subject,
            string description,
            string? relatedEntityType = null,
            int? relatedEntityId = null,
            string? attachmentUrl = null)
        {
            var now = DateTime.UtcNow;
            var (priority, isEmergency) = _slaService.DetermineAutoPriority(category, subCategory, subject, description);
            var slaDeadline = await _slaService.ComputeSlaDeadlineAsync(priority, now);

            var count = await _context.SupportTickets.CountAsync() + 1;
            var ticketNumber = $"TKT-{now.Year}-{count:D5}";

            // Auto-assign to online SupportAgent with fewest open tickets
            var onlineAgentId = await _context.SupportAgentSessions
                .Where(s => s.LogoutAt == null && s.Status == "Online")
                .Select(s => s.AgentId)
                .FirstOrDefaultAsync();

            var ticket = new SupportTicket
            {
                TicketNumber = ticketNumber,
                SubmittedByUserId = userId,
                UserRole = userRole,
                Category = category,
                SubCategory = subCategory,
                Subject = subject,
                Description = description,
                Status = "Open",
                Priority = priority,
                AssignedToAgentId = onlineAgentId,
                RelatedEntityType = relatedEntityType,
                RelatedEntityId = relatedEntityId,
                SlaDeadline = slaDeadline,
                CreatedAt = now,
                UpdatedAt = now
            };

            _context.SupportTickets.Add(ticket);
            await _context.SaveChangesAsync();

            // Initial user message in thread
            _context.SupportTicketReplies.Add(new SupportTicketReply
            {
                TicketId = ticket.Id,
                SenderId = userId,
                SenderRole = "User",
                Message = description,
                IsInternal = false,
                AttachmentUrl = attachmentUrl,
                AttachmentType = string.IsNullOrEmpty(attachmentUrl) ? null : "Image",
                CreatedAt = now
            });

            _context.SupportTicketReplies.Add(new SupportTicketReply
            {
                TicketId = ticket.Id,
                SenderId = userId,
                SenderRole = "System",
                Message = $"Ticket {ticketNumber} created with {priority} priority. SLA deadline: {slaDeadline:MMM dd, HH:mm} UTC.",
                IsInternal = false,
                CreatedAt = now
            });

            await _context.SaveChangesAsync();

            if (isEmergency)
            {
                await _alertService.CreateAlertAsync(
                    "MEDICAL_EMERGENCY",
                    "Critical",
                    $"Medical emergency keywords detected in {ticketNumber}: \"{subject}\". Immediate Admin & Doctor review required.",
                    onlineAgentId,
                    ticket.Id);
            }

            try
            {
                await _hubContext.Clients.Group("SupportAgents").SendAsync("NewSupportTicket", new
                {
                    ticket.Id,
                    ticket.TicketNumber,
                    ticket.Subject,
                    ticket.Priority,
                    ticket.Category,
                    ticket.UserRole
                });
                await _hubContext.Clients.Group("SupportAdmins").SendAsync("NewSupportTicket", new
                {
                    ticket.Id,
                    ticket.TicketNumber,
                    ticket.Subject,
                    ticket.Priority,
                    ticket.Category,
                    ticket.UserRole
                });
            }
            catch { }

            return ticket;
        }

        public async Task<SupportTicketReply> AddReplyAsync(
            int ticketId,
            string senderId,
            string senderRole,
            string message,
            bool isInternal = false,
            string? attachmentUrl = null,
            string? attachmentType = null)
        {
            var ticket = await _context.SupportTickets.FindAsync(ticketId)
                ?? throw new InvalidOperationException("Ticket not found.");

            var now = DateTime.UtcNow;
            var resolvedAttachmentType = !string.IsNullOrEmpty(attachmentType)
                ? attachmentType
                : (string.IsNullOrEmpty(attachmentUrl) ? null : "Image");

            var reply = new SupportTicketReply
            {
                TicketId = ticketId,
                SenderId = senderId,
                SenderRole = senderRole,
                Message = message,
                IsInternal = isInternal,
                AttachmentUrl = attachmentUrl,
                AttachmentType = resolvedAttachmentType,
                CreatedAt = now
            };

            _context.SupportTicketReplies.Add(reply);

            if ((senderRole == "Agent" || senderRole == "Admin") && !isInternal && ticket.FirstResponseAt == null)
            {
                ticket.FirstResponseAt = now;
                if (ticket.Status == "Open") ticket.Status = "InProgress";
            }

            ticket.UpdatedAt = now;
            await _context.SaveChangesAsync();

            if (senderRole == "Agent" || senderRole == "Admin")
            {
                await _auditService.LogAsync(
                    senderId,
                    isInternal ? "INTERNAL_NOTE" : "REPLY_SENT",
                    $"{(isInternal ? "Internal note added" : "Reply sent")} on {ticket.TicketNumber}: {(message.Length > 80 ? message[..80] + "..." : message)}",
                    ticketId,
                    ticket.SubmittedByUserId);
            }

            try
            {
                await _hubContext.Clients.Group($"Ticket_{ticketId}").SendAsync("ReceiveTicketReply", new
                {
                    reply.Id,
                    reply.TicketId,
                    reply.SenderId,
                    reply.SenderRole,
                    reply.Message,
                    reply.IsInternal,
                    reply.AttachmentUrl,
                    reply.CreatedAt
                });
            }
            catch { }

            return reply;
        }

        public async Task UpdateStatusAsync(int ticketId, string actorId, string actorRole, string newStatus)
        {
            var ticket = await _context.SupportTickets.FindAsync(ticketId)
                ?? throw new InvalidOperationException("Ticket not found.");

            var oldStatus = ticket.Status;
            if (oldStatus == newStatus) return;

            var now = DateTime.UtcNow;
            ticket.Status = newStatus;
            ticket.UpdatedAt = now;

            if (newStatus == "Resolved" && ticket.ResolvedAt == null) ticket.ResolvedAt = now;
            if (newStatus == "Closed" && ticket.ClosedAt == null)
            {
                ticket.ClosedAt = now;
                if (ticket.ResolvedAt == null) ticket.ResolvedAt = now;
            }

            _context.SupportTicketReplies.Add(new SupportTicketReply
            {
                TicketId = ticketId,
                SenderId = actorId,
                SenderRole = "System",
                Message = $"Status changed from {oldStatus} to {newStatus} by {actorRole}.",
                IsInternal = false,
                CreatedAt = now
            });

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                actorId,
                "STATUS_CHANGED",
                $"Ticket {ticket.TicketNumber} status changed: {oldStatus} -> {newStatus}",
                ticketId,
                ticket.SubmittedByUserId,
                oldStatus,
                newStatus);
        }

        public async Task UpdatePriorityAsync(int ticketId, string actorId, string newPriority)
        {
            var ticket = await _context.SupportTickets.FindAsync(ticketId)
                ?? throw new InvalidOperationException("Ticket not found.");

            var oldPriority = ticket.Priority;
            if (oldPriority == newPriority) return;

            ticket.Priority = newPriority;
            ticket.SlaDeadline = await _slaService.ComputeSlaDeadlineAsync(newPriority, ticket.CreatedAt);
            ticket.UpdatedAt = DateTime.UtcNow;

            _context.SupportTicketReplies.Add(new SupportTicketReply
            {
                TicketId = ticketId,
                SenderId = actorId,
                SenderRole = "System",
                Message = $"Priority updated from {oldPriority} to {newPriority}.",
                IsInternal = false,
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                actorId,
                "PRIORITY_CHANGED",
                $"Ticket {ticket.TicketNumber} priority changed: {oldPriority} -> {newPriority}",
                ticketId,
                ticket.SubmittedByUserId,
                oldPriority,
                newPriority);
        }

        public async Task EscalateTicketAsync(int ticketId, string actorId, string reason)
        {
            var ticket = await _context.SupportTickets.FindAsync(ticketId)
                ?? throw new InvalidOperationException("Ticket not found.");

            ticket.IsEscalated = true;
            ticket.EscalatedAt = DateTime.UtcNow;
            ticket.EscalatedReason = reason;
            ticket.UpdatedAt = DateTime.UtcNow;

            _context.SupportTicketReplies.Add(new SupportTicketReply
            {
                TicketId = ticketId,
                SenderId = actorId,
                SenderRole = "System",
                Message = $"Ticket escalated to Admin. Reason: {reason}",
                IsInternal = true,
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                actorId,
                "TICKET_ESCALATED",
                $"Ticket {ticket.TicketNumber} escalated to Admin: {reason}",
                ticketId,
                ticket.SubmittedByUserId);

            await _alertService.EvaluateEscalationSpikeAsync(actorId, ticketId);
        }

        public async Task TransferTicketAsync(int ticketId, string fromAgentId, string toAgentId, string reason)
        {
            var ticket = await _context.SupportTickets.FindAsync(ticketId)
                ?? throw new InvalidOperationException("Ticket not found.");

            var oldAgent = ticket.AssignedToAgentId;
            ticket.AssignedToAgentId = toAgentId;
            ticket.UpdatedAt = DateTime.UtcNow;

            _context.SupportTicketReplies.Add(new SupportTicketReply
            {
                TicketId = ticketId,
                SenderId = fromAgentId,
                SenderRole = "System",
                Message = $"Ticket transferred to another agent. Reason: {reason}",
                IsInternal = true,
                CreatedAt = DateTime.UtcNow
            });

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                fromAgentId,
                "TICKET_TRANSFERRED",
                $"Ticket {ticket.TicketNumber} transferred to {toAgentId}: {reason}",
                ticketId,
                ticket.SubmittedByUserId,
                oldAgent,
                toAgentId);

            try
            {
                await _hubContext.Clients.Group($"Agent_{toAgentId}").SendAsync("NewSupportTicket", new
                {
                    ticket.Id,
                    ticket.TicketNumber,
                    ticket.Subject,
                    ticket.Priority,
                    ticket.Category,
                    ticket.UserRole
                });
            }
            catch { }
        }

        public async Task<(bool Success, string Message)> InitiateRefundAsync(int ticketId, string agentId, decimal amount, string reason, int? orderId, int? appointmentId)
        {
            var ticket = await _context.SupportTickets.FindAsync(ticketId);
            if (ticket == null) return (false, "Ticket not found.");

            var perm = await GetOrCreateAgentPermissionAsync(agentId);

            // ── PROTECTED REFUND SYSTEM ──────────────────────────────────────────
            // All refunds require Admin approval regardless of amount or agent limit.
            // No refund is automatically processed — this prevents any agent from
            // issuing refunds without explicit Admin authorization.
            // ─────────────────────────────────────────────────────────────────────
            bool requiresApproval = true; // always
            bool isSelfRefund     = agentId == ticket.SubmittedByUserId;

            var refund = new SupportRefundLog
            {
                TicketId   = ticketId,
                AgentId    = agentId,
                UserId     = ticket.SubmittedByUserId,
                Amount     = amount,
                Reason     = reason,
                OrderId    = orderId,
                AppointmentId = appointmentId,
                Status     = "Pending",
                AdminApprovalRequired = true,
                CreatedAt  = DateTime.UtcNow
            };

            _context.SupportRefundLogs.Add(refund);

            _context.SupportTicketReplies.Add(new SupportTicketReply
            {
                TicketId   = ticketId,
                SenderId   = agentId,
                SenderRole = "System",
                Message    = $"Refund of Rs. {amount:N0} submitted — PENDING Admin Approval. Reason: {reason}",
                IsInternal = true,
                CreatedAt  = DateTime.UtcNow
            });

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                agentId,
                "REFUND_INITIATED",
                $"Refund of Rs. {amount:N0} initiated on {ticket.TicketNumber} (Pending Admin Approval): {reason}",
                ticketId,
                ticket.SubmittedByUserId,
                null,
                $"Rs. {amount:N0} (Pending)",
                forceFlag: isSelfRefund,
                flagReason: isSelfRefund ? "Agent attempted refund to own user account" : null);

            await _alertService.EvaluateRefundAlertsAsync(agentId, ticket.SubmittedByUserId, ticketId, amount);

            return (true, $"Refund request of Rs. {amount:N0} submitted. An Admin must approve it before processing.");
        }

        public async Task SubmitSatisfactionAsync(int ticketId, string userId, int rating, string? comment)
        {
            var ticket = await _context.SupportTickets.FirstOrDefaultAsync(t => t.Id == ticketId && t.SubmittedByUserId == userId)
                ?? throw new InvalidOperationException("Ticket not found.");

            ticket.SatisfactionRating = Math.Clamp(rating, 1, 5);
            ticket.SatisfactionComment = comment;
            ticket.UpdatedAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            if (rating <= 2)
            {
                await _alertService.CreateAlertAsync(
                    "LOW_RATING",
                    "Warning",
                    $"Low CSAT ({rating}/5) received on {ticket.TicketNumber}: \"{comment ?? "No comment"}\"",
                    ticket.AssignedToAgentId,
                    ticket.Id);
            }
        }
    }
}

