using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MedLinkPortal.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MedLinkPortal.BackgroundServices
{
    public class SupportSlaMonitorService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SupportSlaMonitorService> _logger;

        public SupportSlaMonitorService(IServiceScopeFactory scopeFactory, ILogger<SupportSlaMonitorService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
                    using var scope = _scopeFactory.CreateScope();
                    var context = scope.ServiceProvider.GetRequiredService<MedLinkPortal.Models.ApplicationDbContext>();
                    var alertService = scope.ServiceProvider.GetRequiredService<SupportAlertService>();

                    var now = DateTime.UtcNow;
                    var openTickets = await context.SupportTickets
                        .Where(t => t.Status != "Resolved" && t.Status != "Closed")
                        .ToListAsync(stoppingToken);

                    foreach (var t in openTickets)
                    {
                        var remaining = t.SlaDeadline - now;

                        if (remaining.TotalMinutes <= 0)
                        {
                            bool exists = await context.SupportAlerts.AnyAsync(a =>
                                a.TicketId == t.Id && a.AlertType == "SLA_BREACH", stoppingToken);
                            if (!exists)
                            {
                                await alertService.CreateAlertAsync(
                                    "SLA_BREACH",
                                    "Critical",
                                    $"SLA Breached on {t.TicketNumber} ({t.Priority}) — {(string.IsNullOrEmpty(t.AssignedToAgentId) ? "Unassigned" : "Assigned")}.",
                                    t.AssignedToAgentId,
                                    t.Id);

                                if (!t.IsEscalated)
                                {
                                    t.IsEscalated = true;
                                    t.EscalatedAt = now;
                                    t.EscalatedReason = "Auto-escalated due to SLA breach.";
                                    await context.SaveChangesAsync(stoppingToken);
                                }
                            }
                        }
                        else if (remaining.TotalMinutes <= 30)
                        {
                            bool exists = await context.SupportAlerts.AnyAsync(a =>
                                a.TicketId == t.Id && a.AlertType == "SLA_WARNING", stoppingToken);
                            if (!exists)
                            {
                                await alertService.CreateAlertAsync(
                                    "SLA_WARNING",
                                    "Warning",
                                    $"SLA Warning: {t.TicketNumber} expires in {(int)Math.Ceiling(remaining.TotalMinutes)} minutes.",
                                    t.AssignedToAgentId,
                                    t.Id);
                            }
                        }
                    }

                    // Inactive agent check (30+ min no activity while Online)
                    var inactiveCutoff = now.AddMinutes(-30);
                    var inactiveSessions = await context.SupportAgentSessions
                        .Where(s => s.LogoutAt == null && s.Status == "Online" && s.LastActivityAt < inactiveCutoff)
                        .ToListAsync(stoppingToken);

                    foreach (var sess in inactiveSessions)
                    {
                        sess.Status = "Away";
                        await context.SaveChangesAsync(stoppingToken);

                        bool recentAlert = await context.SupportAlerts.AnyAsync(a =>
                            a.AgentId == sess.AgentId &&
                            a.AlertType == "AGENT_INACTIVE" &&
                            a.CreatedAt >= now.AddHours(-1), stoppingToken);

                        if (!recentAlert)
                        {
                            await alertService.CreateAlertAsync(
                                "AGENT_INACTIVE",
                                "Warning",
                                $"Support Agent inactive for 30+ minutes during active shift (automatically marked Away).",
                                sess.AgentId,
                                null);
                        }
                    }
                }
                catch (TaskCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "SupportSlaMonitorService cycle warning");
                }
            }
        }
    }
}

