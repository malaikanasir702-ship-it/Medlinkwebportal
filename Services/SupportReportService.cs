using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Services
{
    public class AgentPerformanceRow
    {
        public string AgentId { get; set; } = string.Empty;
        public string AgentName { get; set; } = string.Empty;
        public string AgentEmail { get; set; } = string.Empty;
        public int TicketsAssigned { get; set; }
        public int TicketsResolved { get; set; }
        public double ResolutionRatePercent { get; set; }
        public double AvgFirstResponseMin { get; set; }
        public double AvgResolutionHours { get; set; }
        public int SlaBreaches { get; set; }
        public double AvgCsat { get; set; }
        public decimal TotalRefunds { get; set; }
        public int Escalations { get; set; }
        public bool NeedsAttention { get; set; }
    }

    public class SupportReportService
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;

        public SupportReportService(ApplicationDbContext context, UserManager<ApplicationUser> userManager)
        {
            _context = context;
            _userManager = userManager;
        }

        public async Task<List<AgentPerformanceRow>> GetAgentPerformanceAsync(int days = 7)
        {
            var since = DateTime.UtcNow.AddDays(-days);
            var agents = await _userManager.GetUsersInRoleAsync("SupportAgent");
            var agentIds = agents.Select(a => a.Id).ToHashSet();

            var tickets = await _context.SupportTickets
                .AsNoTracking()
                .Where(t => t.CreatedAt >= since && t.AssignedToAgentId != null && agentIds.Contains(t.AssignedToAgentId))
                .ToListAsync();

            var refunds = await _context.SupportRefundLogs
                .AsNoTracking()
                .Where(r => r.CreatedAt >= since && agentIds.Contains(r.AgentId))
                .ToListAsync();

            var escalations = await _context.SupportAgentAuditLogs
                .AsNoTracking()
                .Where(l => l.Timestamp >= since && l.Action == "TICKET_ESCALATED" && agentIds.Contains(l.AgentId))
                .ToListAsync();

            var now = DateTime.UtcNow;
            var rows = new List<AgentPerformanceRow>();

            foreach (var ag in agents)
            {
                var agTickets = tickets.Where(t => t.AssignedToAgentId == ag.Id).ToList();
                var resolved = agTickets.Where(t => t.Status == "Resolved" || t.Status == "Closed").ToList();
                var assignedCount = agTickets.Count;
                var resolvedCount = resolved.Count;
                var resRate = assignedCount > 0 ? Math.Round((double)resolvedCount / assignedCount * 100.0, 1) : 100.0;

                var firstRespList = agTickets
                    .Where(t => t.FirstResponseAt.HasValue)
                    .Select(t => (t.FirstResponseAt!.Value - t.CreatedAt).TotalMinutes)
                    .ToList();
                var avgFirstResp = firstRespList.Any() ? Math.Round(firstRespList.Average(), 1) : 0.0;

                var resHoursList = resolved
                    .Where(t => t.ResolvedAt.HasValue)
                    .Select(t => (t.ResolvedAt!.Value - t.CreatedAt).TotalHours)
                    .ToList();
                var avgResHours = resHoursList.Any() ? Math.Round(resHoursList.Average(), 1) : 0.0;

                var breaches = agTickets.Count(t =>
                    (t.ResolvedAt.HasValue && t.ResolvedAt.Value > t.SlaDeadline) ||
                    (!t.ResolvedAt.HasValue && now > t.SlaDeadline && t.Status != "Resolved" && t.Status != "Closed"));

                var csatList = agTickets.Where(t => t.SatisfactionRating.HasValue).Select(t => (double)t.SatisfactionRating!.Value).ToList();
                var avgCsat = csatList.Any() ? Math.Round(csatList.Average(), 2) : 0.0;

                var totalRefund = refunds.Where(r => r.AgentId == ag.Id).Sum(r => r.Amount);
                var escCount = escalations.Count(e => e.AgentId == ag.Id);

                bool needsAttention = (assignedCount > 0 && resRate < 75.0)
                                   || (csatList.Any() && avgCsat < 3.5)
                                   || breaches >= 3
                                   || escCount >= 5;

                rows.Add(new AgentPerformanceRow
                {
                    AgentId = ag.Id,
                    AgentName = !string.IsNullOrWhiteSpace(ag.FullName) ? ag.FullName : (ag.Email ?? "Agent"),
                    AgentEmail = ag.Email ?? "",
                    TicketsAssigned = assignedCount,
                    TicketsResolved = resolvedCount,
                    ResolutionRatePercent = resRate,
                    AvgFirstResponseMin = avgFirstResp,
                    AvgResolutionHours = avgResHours,
                    SlaBreaches = breaches,
                    AvgCsat = avgCsat,
                    TotalRefunds = totalRefund,
                    Escalations = escCount,
                    NeedsAttention = needsAttention
                });
            }

            return rows.OrderByDescending(r => r.TicketsAssigned).ToList();
        }
    }
}

