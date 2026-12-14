using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using MedLinkPortal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class SupportController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SupportTicketService _ticketService;
        private readonly SupportAuditService _auditService;
        private readonly SupportReportService _reportService;
        private readonly INotificationService _notificationService;

        public SupportController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            SupportTicketService ticketService,
            SupportAuditService auditService,
            SupportReportService reportService,
            INotificationService notificationService)
        {
            _context = context;
            _userManager = userManager;
            _ticketService = ticketService;
            _auditService = auditService;
            _reportService = reportService;
            _notificationService = notificationService;
        }

        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var now = DateTime.UtcNow;
            var tickets = await _context.SupportTickets
                .Include(t => t.SubmittedByUser)
                .Include(t => t.AssignedToAgent)
                .AsNoTracking()
                .ToListAsync();

            var openCount = tickets.Count(t => t.Status == "Open" || t.Status == "Pending");
            var inProgCount = tickets.Count(t => t.Status == "InProgress");
            var resolvedCount = tickets.Count(t => t.Status == "Resolved" || t.Status == "Closed");
            var breachedCount = tickets.Count(t => t.Status != "Resolved" && t.Status != "Closed" && t.SlaDeadline < now);
            var csatList = tickets.Where(t => t.SatisfactionRating.HasValue).Select(t => (double)t.SatisfactionRating!.Value).ToList();
            var avgCsat = csatList.Any() ? Math.Round(csatList.Average(), 1) : 0.0;

            var agents = await _userManager.GetUsersInRoleAsync("SupportAgent");
            var sessions = await _context.SupportAgentSessions
                .AsNoTracking()
                .Where(s => s.LoginAt.Date == now.Date || s.LogoutAt == null)
                .OrderByDescending(s => s.LoginAt)
                .ToListAsync();

            var agentRows = agents.Select(ag =>
            {
                var sess = sessions.FirstOrDefault(s => s.AgentId == ag.Id && s.LogoutAt == null)
                           ?? sessions.FirstOrDefault(s => s.AgentId == ag.Id);
                var agTickets = tickets.Where(t => t.AssignedToAgentId == ag.Id).ToList();
                var agCsat = agTickets.Where(t => t.SatisfactionRating.HasValue).Select(t => (double)t.SatisfactionRating!.Value).ToList();

                return new AgentLiveRow
                {
                    AgentId = ag.Id,
                    FullName = !string.IsNullOrWhiteSpace(ag.FullName) ? ag.FullName : (ag.Email ?? "Agent"),
                    Email = ag.Email ?? "",
                    Status = sess != null && sess.LogoutAt == null ? sess.Status : "Offline",
                    OnlineMinutes = sess?.TotalOnlineMin ?? 0,
                    LastActivityAt = sess?.LastActivityAt,
                    CurrentRoute = sess?.CurrentRoute ?? "—",
                    IpAddress = sess?.IpAddress ?? "—",
                    DeviceInfo = sess?.DeviceInfo ?? "—",
                    TicketsCount = agTickets.Count(t => t.CreatedAt.Date == now.Date || t.Status != "Closed"),
                    OpenCount = agTickets.Count(t => t.Status != "Resolved" && t.Status != "Closed"),
                    UrgentCount = agTickets.Count(t => t.Priority == "Urgent" && t.Status != "Closed"),
                    BreachedCount = agTickets.Count(t => t.Status != "Resolved" && t.Status != "Closed" && t.SlaDeadline < now),
                    ResolvedToday = agTickets.Count(t => t.ResolvedAt.HasValue && t.ResolvedAt.Value.Date == now.Date),
                    AvgCsat = agCsat.Any() ? Math.Round(agCsat.Average(), 1) : 0.0
                };
            }).ToList();

            var deptStats = tickets
                .GroupBy(t => t.Category)
                .Select(g => new DepartmentStatRow
                {
                    Department = g.Key,
                    Total = g.Count(),
                    Open = g.Count(x => x.Status == "Open" || x.Status == "Pending"),
                    InProgress = g.Count(x => x.Status == "InProgress"),
                    Resolved = g.Count(x => x.Status == "Resolved" || x.Status == "Closed"),
                    Breached = g.Count(x => x.Status != "Resolved" && x.Status != "Closed" && x.SlaDeadline < now)
                })
                .OrderByDescending(d => d.Total)
                .ToList();

            var dataAccessAudits = await _context.DataAccessLogs
                .Include(d => d.AccessedByUser)
                .Include(d => d.PatientUser)
                .Where(d => d.AccessedByRole == "SupportAgent")
                .OrderByDescending(d => d.Timestamp)
                .Take(40)
                .ToListAsync();

            var loginAttempts = await _context.SupportLoginAttempts
                .OrderByDescending(l => l.Timestamp)
                .Take(40)
                .ToListAsync();

            var permHistory = await _context.SupportPermissionChangeLogs
                .Include(p => p.Agent)
                .Include(p => p.ChangedByAdmin)
                .OrderByDescending(p => p.Timestamp)
                .Take(30)
                .ToListAsync();

            var pendingActionRequests = await _context.SupportAdminActionRequests
                .Include(r => r.Agent)
                .Include(r => r.TargetUser)
                .Where(r => r.Status == "Pending")
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            var agentComparison = await _reportService.GetAgentPerformanceAsync(7);

            var alerts = await _context.SupportAlerts
                .Include(a => a.Agent)
                .OrderByDescending(a => a.CreatedAt)
                .Take(25)
                .ToListAsync();

            var escalatedTickets = tickets
                .Where(t => t.IsEscalated && t.Status != "Closed")
                .OrderByDescending(t => t.EscalatedAt ?? t.CreatedAt)
                .ToList();

            var pendingRefunds = await _context.SupportRefundLogs
                .Include(r => r.Agent)
                .Include(r => r.User)
                .Include(r => r.Ticket)
                .Where(r => r.Status == "Pending")
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            ViewBag.OpenCount = openCount;
            ViewBag.InProgCount = inProgCount;
            ViewBag.ResolvedCount = resolvedCount;
            ViewBag.BreachedCount = breachedCount;
            ViewBag.AvgCsat = avgCsat;
            ViewBag.Agents = agentRows;
            ViewBag.Alerts = alerts;
            ViewBag.EscalatedTickets = escalatedTickets;
            ViewBag.PendingRefunds = pendingRefunds;
            ViewBag.RecentTickets = tickets.OrderByDescending(t => t.CreatedAt).Take(15).ToList();
            ViewBag.DepartmentStats = deptStats;
            ViewBag.DataAccessAudits = dataAccessAudits;
            ViewBag.LoginAttempts = loginAttempts;
            ViewBag.PermissionHistory = permHistory;
            ViewBag.PendingActionRequests = pendingActionRequests;
            ViewBag.AgentComparison = agentComparison;

            return View();
        }

        [HttpGet]
        public async Task<IActionResult> AgentProfile(string id, string? actionFilter = null)
        {
            var agent = await _userManager.FindByIdAsync(id);
            if (agent == null) return NotFound();

            var now = DateTime.UtcNow;
            var today = now.Date;

            var logsQuery = _context.SupportAgentAuditLogs
                .Where(l => l.AgentId == id);
            if (!string.IsNullOrWhiteSpace(actionFilter))
            {
                logsQuery = logsQuery.Where(l => l.Action == actionFilter);
            }

            var logs = await logsQuery
                .OrderByDescending(l => l.Timestamp)
                .Take(200)
                .ToListAsync();

            var tickets = await _context.SupportTickets
                .Include(t => t.SubmittedByUser)
                .Where(t => t.AssignedToAgentId == id)
                .OrderByDescending(t => t.CreatedAt)
                .Take(50)
                .ToListAsync();

            var todaySession = await _context.SupportAgentSessions
                .Where(s => s.AgentId == id && s.LoginAt.Date == today)
                .OrderByDescending(s => s.LoginAt)
                .FirstOrDefaultAsync();

            var refundsToday = await _context.SupportRefundLogs
                .Where(r => r.AgentId == id && r.CreatedAt.Date == today)
                .SumAsync(r => (decimal?)r.Amount) ?? 0m;

            var permission = await _ticketService.GetOrCreateAgentPermissionAsync(id);

            ViewBag.Agent = agent;
            ViewBag.TodaySession = todaySession;
            ViewBag.TicketsToday = tickets.Count(t => t.CreatedAt.Date == today);
            ViewBag.ResolvedToday = tickets.Count(t => t.ResolvedAt.HasValue && t.ResolvedAt.Value.Date == today);
            ViewBag.EscalatedToday = logs.Count(l => l.Action == "TICKET_ESCALATED" && l.Timestamp.Date == today);
            ViewBag.RefundsToday = refundsToday;
            ViewBag.AuditLogs = logs;
            ViewBag.Tickets = tickets;
            ViewBag.Permission = permission;
            ViewBag.ActionFilter = actionFilter;

            return View();
        }

        [HttpGet]
        public async Task<IActionResult> ExportAgentAuditCsv(string id)
        {
            var logs = await _context.SupportAgentAuditLogs
                .Where(l => l.AgentId == id)
                .OrderByDescending(l => l.Timestamp)
                .ToListAsync();

            var sb = new StringBuilder();
            sb.AppendLine("TimestampUTC,Action,TicketId,TargetUserId,OldValue,NewValue,Description,IpAddress,IsFlagged,FlagReason");
            string Esc(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";

            foreach (var l in logs)
            {
                sb.AppendLine(string.Join(",",
                    Esc(l.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")),
                    Esc(l.Action),
                    l.TicketId?.ToString() ?? "",
                    Esc(l.TargetUserId),
                    Esc(l.OldValue),
                    Esc(l.NewValue),
                    Esc(l.Description),
                    Esc(l.IpAddress),
                    l.IsFlagged ? "TRUE" : "FALSE",
                    Esc(l.FlagReason)));
            }

            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", $"Agent_Audit_{id}_{DateTime.UtcNow:yyyyMMdd}.csv");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdatePermissions(
            string agentId,
            bool canViewTickets,
            bool canReplyToUser,
            bool canChangeStatus,
            bool canAddInternalNotes,
            bool canEscalateToAdmin,
            decimal maxRefundLimit,
            bool canCancelOrders,
            bool canSuspendAccounts,
            bool canUnlockAccounts,
            bool canViewSensitiveMedicalInfo = false,
            bool canManageAppointments = true,
            bool canViewPayments = true)
        {
            var adminId = _userManager.GetUserId(User)!;
            var perm = await _ticketService.GetOrCreateAgentPermissionAsync(agentId);

            void Track(string name, string oldVal, string newVal)
            {
                if (oldVal != newVal)
                {
                    _context.SupportPermissionChangeLogs.Add(new SupportPermissionChangeLog
                    {
                        AgentId = agentId,
                        ChangedByAdminId = adminId,
                        PermissionName = name,
                        OldValue = oldVal,
                        NewValue = newVal,
                        Timestamp = DateTime.UtcNow
                    });
                }
            }

            Track("CanViewTickets", perm.CanViewTickets.ToString(), canViewTickets.ToString());
            Track("CanReplyToUser", perm.CanReplyToUser.ToString(), canReplyToUser.ToString());
            Track("CanChangeStatus", perm.CanChangeStatus.ToString(), canChangeStatus.ToString());
            Track("CanAddInternalNotes", perm.CanAddInternalNotes.ToString(), canAddInternalNotes.ToString());
            Track("CanEscalateToAdmin", perm.CanEscalateToAdmin.ToString(), canEscalateToAdmin.ToString());
            Track("MaxRefundLimit", perm.MaxRefundLimit.ToString("0.00"), Math.Max(0, maxRefundLimit).ToString("0.00"));
            Track("CanCancelOrders", perm.CanCancelOrders.ToString(), canCancelOrders.ToString());
            Track("CanSuspendAccounts", perm.CanSuspendAccounts.ToString(), canSuspendAccounts.ToString());
            Track("CanUnlockAccounts", perm.CanUnlockAccounts.ToString(), canUnlockAccounts.ToString());
            Track("CanViewSensitiveMedicalInfo", perm.CanViewSensitiveMedicalInfo.ToString(), canViewSensitiveMedicalInfo.ToString());
            Track("CanManageAppointments", perm.CanManageAppointments.ToString(), canManageAppointments.ToString());
            Track("CanViewPayments", perm.CanViewPayments.ToString(), canViewPayments.ToString());

            perm.CanViewTickets = canViewTickets;
            perm.CanReplyToUser = canReplyToUser;
            perm.CanChangeStatus = canChangeStatus;
            perm.CanAddInternalNotes = canAddInternalNotes;
            perm.CanEscalateToAdmin = canEscalateToAdmin;
            perm.MaxRefundLimit = Math.Max(0, maxRefundLimit);
            perm.CanCancelOrders = canCancelOrders;
            perm.CanSuspendAccounts = canSuspendAccounts;
            perm.CanUnlockAccounts = canUnlockAccounts;
            perm.CanViewSensitiveMedicalInfo = canViewSensitiveMedicalInfo;
            perm.CanManageAppointments = canManageAppointments;
            perm.CanViewPayments = canViewPayments;
            perm.UpdatedAt = DateTime.UtcNow;
            perm.UpdatedByAdminId = adminId;

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(adminId, "PERMISSION_CHANGED", $"Admin updated permissions for Agent {agentId} (MedicalAccess: {perm.CanViewSensitiveMedicalInfo}, MaxRefund: Rs. {perm.MaxRefundLimit:N0})", null, agentId);
            TempData["SuccessMessage"] = "Agent permissions updated and logged to Permission Change History.";
            return RedirectToAction(nameof(AgentProfile), new { id = agentId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReviewActionRequest(int requestId, bool approve, string? adminNote)
        {
            var adminId = _userManager.GetUserId(User)!;
            var req = await _context.SupportAdminActionRequests.FindAsync(requestId);
            if (req == null) return NotFound();

            req.Status = approve ? "Approved" : "Rejected";
            req.ReviewedByAdminId = adminId;
            req.AdminNote = adminNote?.Trim();
            req.ReviewedAt = DateTime.UtcNow;

            if (approve && req.ActionType == "MEDICAL_RECORD_ACCESS")
            {
                var perm = await _ticketService.GetOrCreateAgentPermissionAsync(req.AgentId);
                if (!perm.CanViewSensitiveMedicalInfo)
                {
                    _context.SupportPermissionChangeLogs.Add(new SupportPermissionChangeLog
                    {
                        AgentId = req.AgentId,
                        ChangedByAdminId = adminId,
                        PermissionName = "CanViewSensitiveMedicalInfo",
                        OldValue = "False",
                        NewValue = "True",
                        Timestamp = DateTime.UtcNow
                    });
                    perm.CanViewSensitiveMedicalInfo = true;
                    perm.UpdatedAt = DateTime.UtcNow;
                    perm.UpdatedByAdminId = adminId;
                }
            }

            await _context.SaveChangesAsync();
            await _auditService.LogAsync(adminId, "ADMIN_ACTION_REVIEWED", $"Admin {(approve ? "approved" : "rejected")} {req.ActionType} request #{req.Id} for Agent {req.AgentId}", null, req.TargetUserId);
            TempData["SuccessMessage"] = $"Action request #{requestId} {(approve ? "approved" : "rejected")}.";
            return RedirectToAction(nameof(Index));
        }

        [HttpGet]
        public async Task<IActionResult> ExportDataAccessAuditCsv()
        {
            var logs = await _context.DataAccessLogs
                .Include(d => d.AccessedByUser)
                .Include(d => d.PatientUser)
                .Where(d => d.AccessedByRole == "SupportAgent")
                .OrderByDescending(d => d.Timestamp)
                .ToListAsync();

            var sb = new StringBuilder();
            sb.AppendLine("TimestampUTC,Agent,Patient,Resource,AccessType,Purpose,IpAddress");
            string Esc(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
            foreach (var l in logs)
            {
                sb.AppendLine(string.Join(",",
                    Esc(l.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")),
                    Esc(l.AccessedByUser?.FullName ?? l.AccessedByUserId),
                    Esc(l.PatientUser?.FullName ?? l.PatientUserId),
                    Esc(l.ResourceName),
                    Esc(l.AccessType),
                    Esc(l.Purpose),
                    Esc(l.IpAddress)));
            }
            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", $"DataAccess_Audit_{DateTime.UtcNow:yyyyMMdd}.csv");
        }

        [HttpGet]
        public async Task<IActionResult> ExportAllAgentAuditsCsv()
        {
            var logs = await _context.SupportAgentAuditLogs
                .Include(l => l.Agent)
                .OrderByDescending(l => l.Timestamp)
                .Take(2000)
                .ToListAsync();

            var sb = new StringBuilder();
            sb.AppendLine("TimestampUTC,Agent,Action,TicketId,TargetUserId,Description,IpAddress,IsFlagged,FlagReason");
            string Esc(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
            foreach (var l in logs)
            {
                sb.AppendLine(string.Join(",",
                    Esc(l.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")),
                    Esc(l.Agent?.FullName ?? l.AgentId),
                    Esc(l.Action),
                    l.TicketId?.ToString() ?? "",
                    Esc(l.TargetUserId),
                    Esc(l.Description),
                    Esc(l.IpAddress),
                    l.IsFlagged ? "TRUE" : "FALSE",
                    Esc(l.FlagReason)));
            }
            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", $"All_Support_Audits_{DateTime.UtcNow:yyyyMMdd}.csv");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> FlagAuditLog(int logId, string agentId, string reason)
        {
            var log = await _context.SupportAgentAuditLogs.FindAsync(logId);
            if (log != null)
            {
                log.IsFlagged = true;
                log.FlagReason = string.IsNullOrWhiteSpace(reason) ? "Flagged suspicious by Admin" : reason.Trim();
                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = "Audit log entry flagged as suspicious.";
            }
            return RedirectToAction(nameof(AgentProfile), new { id = agentId });
        }

        // Read-Only Immutable Conversation Archive + Admin Escalation Controls
        [HttpGet]
        public async Task<IActionResult> Ticket(int id)
        {
            var ticket = await _context.SupportTickets
                .Include(t => t.SubmittedByUser)
                .Include(t => t.AssignedToAgent)
                .Include(t => t.Replies.OrderBy(r => r.CreatedAt))
                    .ThenInclude(r => r.Sender)
                .FirstOrDefaultAsync(t => t.Id == id);

            if (ticket == null) return NotFound();

            ViewBag.Agents = await _userManager.GetUsersInRoleAsync("SupportAgent");
            ViewBag.AuditLogs = await _context.SupportAgentAuditLogs
                .Include(l => l.Agent)
                .Where(l => l.TicketId == id)
                .OrderByDescending(l => l.Timestamp)
                .ToListAsync();
            ViewBag.Refunds = await _context.SupportRefundLogs
                .Include(r => r.Agent)
                .Where(r => r.TicketId == id)
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            return View(ticket);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AdminReply(int ticketId, string message, bool isInternal = false)
        {
            if (string.IsNullOrWhiteSpace(message)) return RedirectToAction(nameof(Ticket), new { id = ticketId });
            var adminId = _userManager.GetUserId(User)!;
            await _ticketService.AddReplyAsync(ticketId, adminId, "Admin", message.Trim(), isInternal);
            return RedirectToAction(nameof(Ticket), new { id = ticketId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResolveOrReassign(int ticketId, string actionType, string? assignToAgentId)
        {
            var adminId = _userManager.GetUserId(User)!;
            var ticket = await _context.SupportTickets.FindAsync(ticketId);
            if (ticket == null) return NotFound();

            if (actionType == "resolve")
            {
                await _ticketService.UpdateStatusAsync(ticketId, adminId, "Admin", "Resolved");
                ticket.IsEscalated = false;
                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = "Ticket resolved by Admin.";
            }
            else if (actionType == "sendback")
            {
                ticket.IsEscalated = false;
                ticket.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync();
                await _ticketService.AddReplyAsync(ticketId, adminId, "System", "Admin returned ticket to agent queue.", true);
                TempData["SuccessMessage"] = "Ticket returned to agent queue.";
            }
            else if (actionType == "reassign" && !string.IsNullOrEmpty(assignToAgentId))
            {
                var old = ticket.AssignedToAgentId;
                ticket.AssignedToAgentId = assignToAgentId;
                ticket.IsEscalated = false;
                ticket.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync();
                await _auditService.LogAsync(adminId, "TICKET_ASSIGNED", $"Admin reassigned {ticket.TicketNumber}", ticketId, ticket.SubmittedByUserId, old, assignToAgentId);
                TempData["SuccessMessage"] = "Ticket reassigned.";
            }

            return RedirectToAction(nameof(Ticket), new { id = ticketId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApproveRefund(int refundId, bool approve)
        {
            var adminId = _userManager.GetUserId(User)!;
            var refund = await _context.SupportRefundLogs.FindAsync(refundId);
            if (refund == null) return NotFound();

            refund.Status = approve ? "Approved" : "Rejected";
            refund.ApprovedByAdminId = adminId;
            refund.ApprovedAt = DateTime.UtcNow;

            if (approve)
            {
                if (refund.OrderId.HasValue)
                {
                    var order = await _context.PharmacyOrders.FindAsync(refund.OrderId.Value);
                    if (order != null)
                    {
                        order.PaymentStatus = "Refunded";
                        order.Status = PharmacyOrderStatus.Cancelled;
                        order.UpdatedAt = DateTime.UtcNow;
                    }
                }

                if (refund.AppointmentId.HasValue)
                {
                    var appt = await _context.Appointments.FindAsync(refund.AppointmentId.Value);
                    if (appt != null && appt.Status != "Completed")
                    {
                        appt.Status = "Refunded";
                        appt.Notes = $"{appt.Notes} [Refund #{refund.Id} approved by Admin]".Trim();
                    }
                }
            }

            if (refund.TicketId > 0)
            {
                _context.SupportTicketReplies.Add(new SupportTicketReply
                {
                    TicketId = refund.TicketId,
                    SenderId = adminId,
                    SenderRole = "System",
                    Message = approve
                        ? $"Admin approved refund #{refund.Id} for Rs. {refund.Amount:N0}."
                        : $"Admin rejected refund request #{refund.Id} for Rs. {refund.Amount:N0}.",
                    IsInternal = false,
                    CreatedAt = DateTime.UtcNow
                });
            }

            await _context.SaveChangesAsync();

            if (!string.IsNullOrEmpty(refund.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    refund.UserId,
                    approve ? "Refund Approved" : "Refund Request Update",
                    approve
                        ? $"Your refund request (#{refund.Id}) of Rs. {refund.Amount:N0} has been approved."
                        : $"Your refund request (#{refund.Id}) of Rs. {refund.Amount:N0} was not approved. Please check your support ticket for details.",
                    "credit-card",
                    approve ? "emerald" : "amber");
            }

            await _auditService.LogAsync(adminId, "REFUND_REVIEWED", $"Admin {(approve ? "approved" : "rejected")} refund #{refundId} (Rs. {refund.Amount:N0})", refund.TicketId, refund.UserId);
            TempData["SuccessMessage"] = $"Refund #{refundId} {(approve ? "approved" : "rejected")}.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkAlertRead(int alertId, string? adminNote)
        {
            var alert = await _context.SupportAlerts.FindAsync(alertId);
            if (alert != null)
            {
                alert.IsRead = true;
                alert.IsActedUpon = true;
                if (!string.IsNullOrWhiteSpace(adminNote)) alert.AdminNote = adminNote.Trim();
                await _context.SaveChangesAsync();
            }
            return RedirectToAction(nameof(Index));
        }

        [HttpGet]
        public async Task<IActionResult> Performance(int days = 7)
        {
            var rows = await _reportService.GetAgentPerformanceAsync(days);
            ViewBag.Days = days;
            return View(rows);
        }

        [HttpGet]
        public async Task<IActionResult> ExportPerformanceCsv(int days = 7)
        {
            var rows = await _reportService.GetAgentPerformanceAsync(days);
            var sb = new StringBuilder();
            sb.AppendLine("AgentName,Email,TicketsAssigned,TicketsResolved,ResolutionRate%,AvgFirstResponseMin,AvgResolutionHours,SlaBreaches,AvgCSAT,TotalRefundsPKR,Escalations,NeedsAttention");
            string Esc(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";

            foreach (var r in rows)
            {
                sb.AppendLine(string.Join(",",
                    Esc(r.AgentName),
                    Esc(r.AgentEmail),
                    r.TicketsAssigned,
                    r.TicketsResolved,
                    r.ResolutionRatePercent,
                    r.AvgFirstResponseMin,
                    r.AvgResolutionHours,
                    r.SlaBreaches,
                    r.AvgCsat,
                    r.TotalRefunds,
                    r.Escalations,
                    r.NeedsAttention ? "YES" : "NO"));
            }

            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", $"Support_Performance_{days}d_{DateTime.UtcNow:yyyyMMdd}.csv");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateAgent(string fullName, string email, string password)
        {
            if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            {
                TempData["ErrorMessage"] = "Full name, email, and password are required.";
                return RedirectToAction(nameof(Index));
            }

            if (await _userManager.FindByEmailAsync(email.Trim()) != null)
            {
                TempData["ErrorMessage"] = "A user with this email already exists.";
                return RedirectToAction(nameof(Index));
            }

            var parts = fullName.Trim().Split(' ', 2);
            var user = new ApplicationUser
            {
                UserName = email.Trim(),
                Email = email.Trim(),
                EmailConfirmed = true,
                FirstName = parts[0],
                LastName = parts.Length > 1 ? parts[1] : "",
                PhoneNumber = "+923000000000"
            };

            var res = await _userManager.CreateAsync(user, password);
            if (res.Succeeded)
            {
                await _userManager.AddToRoleAsync(user, "SupportAgent");
                await _ticketService.GetOrCreateAgentPermissionAsync(user.Id);
                TempData["SuccessMessage"] = $"Support Agent '{fullName}' created successfully.";
            }
            else
            {
                TempData["ErrorMessage"] = string.Join("; ", res.Errors.Select(e => e.Description));
            }

            return RedirectToAction(nameof(Index));
        }
    }

    public class AgentLiveRow
    {
        public string AgentId { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Status { get; set; } = "Offline";
        public int OnlineMinutes { get; set; }
        public DateTime? LastActivityAt { get; set; }
        public string CurrentRoute { get; set; } = "—";
        public string IpAddress { get; set; } = "—";
        public string DeviceInfo { get; set; } = "—";
        public int TicketsCount { get; set; }
        public int OpenCount { get; set; }
        public int UrgentCount { get; set; }
        public int BreachedCount { get; set; }
        public int ResolvedToday { get; set; }
        public double AvgCsat { get; set; }
    }

    public class DepartmentStatRow
    {
        public string Department { get; set; } = string.Empty;
        public int Total { get; set; }
        public int Open { get; set; }
        public int InProgress { get; set; }
        public int Resolved { get; set; }
        public int Breached { get; set; }
    }
}

