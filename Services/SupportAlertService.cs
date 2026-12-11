using System;
using System.Linq;
using System.Threading.Tasks;
using MedLinkPortal.Hubs;
using MedLinkPortal.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Services
{
    public class SupportAlertService
    {
        private readonly ApplicationDbContext _context;
        private readonly IHubContext<SupportHub> _hubContext;

        public SupportAlertService(ApplicationDbContext context, IHubContext<SupportHub> hubContext)
        {
            _context = context;
            _hubContext = hubContext;
        }

        public async Task<SupportAlert> CreateAlertAsync(
            string alertType,
            string severity,
            string message,
            string? agentId = null,
            int? ticketId = null)
        {
            var alert = new SupportAlert
            {
                AlertType = alertType,
                Severity = severity,
                AgentId = agentId,
                TicketId = ticketId,
                Message = message,
                IsRead = false,
                IsActedUpon = false,
                CreatedAt = DateTime.UtcNow
            };

            _context.SupportAlerts.Add(alert);
            await _context.SaveChangesAsync();

            try
            {
                await _hubContext.Clients.Group("SupportAdmins").SendAsync("NewSupportAlert", new
                {
                    alert.Id,
                    alert.AlertType,
                    alert.Severity,
                    alert.Message,
                    alert.AgentId,
                    alert.TicketId,
                    alert.CreatedAt
                });
            }
            catch
            {
                // SignalR broadcast is best-effort
            }

            return alert;
        }

        public async Task EvaluateRefundAlertsAsync(string agentId, string targetUserId, int ticketId, decimal amount)
        {
            if (agentId == targetUserId)
            {
                await CreateAlertAsync(
                    "SUSPICIOUS_REFUND",
                    "Critical",
                    $"Self-refund attempt blocked/flagged: Agent initiated Rs. {amount:N0} refund to own account on Ticket #{ticketId}.",
                    agentId,
                    ticketId);
            }

            if (amount > 3000m)
            {
                await CreateAlertAsync(
                    "LARGE_REFUND",
                    "Warning",
                    $"Large refund of Rs. {amount:N0} initiated on Ticket #{ticketId} — Admin approval required.",
                    agentId,
                    ticketId);
            }

            var oneHourAgo = DateTime.UtcNow.AddHours(-1);
            var recentRefunds = await _context.SupportRefundLogs
                .CountAsync(r => r.AgentId == agentId && r.CreatedAt >= oneHourAgo);

            if (recentRefunds >= 5)
            {
                await CreateAlertAsync(
                    "REFUND_SPIKE",
                    "Critical",
                    $"Refund spike detected: Agent issued {recentRefunds} refunds in the past 1 hour.",
                    agentId,
                    ticketId);
            }
        }

        public async Task EvaluateEscalationSpikeAsync(string agentId, int ticketId)
        {
            var oneDayAgo = DateTime.UtcNow.AddDays(-1);
            var escalationsToday = await _context.SupportAgentAuditLogs
                .CountAsync(l => l.AgentId == agentId && l.Action == "TICKET_ESCALATED" && l.Timestamp >= oneDayAgo);

            if (escalationsToday >= 5)
            {
                await CreateAlertAsync(
                    "ESCALATION_SPIKE",
                    "Warning",
                    $"Escalation spike: Agent escalated {escalationsToday} tickets in the last 24 hours.",
                    agentId,
                    ticketId);
            }
        }
    }
}

