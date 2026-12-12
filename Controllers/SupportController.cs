using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using MedLinkPortal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace MedLinkPortal.Controllers
{
    [Authorize]
    public class SupportController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SupportTicketService _ticketService;
        private readonly SupportAuditService _auditService;
        private readonly INotificationService _notificationService;
        private readonly IConfiguration _configuration;

        public SupportController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            SupportTicketService ticketService,
            SupportAuditService auditService,
            INotificationService notificationService,
            IConfiguration configuration)
        {
            _context = context;
            _userManager = userManager;
            _ticketService = ticketService;
            _auditService = auditService;
            _notificationService = notificationService;
            _configuration = configuration;
        }

        private async Task<PatientDashboardModel> GetBaseModelAsync()
        {
            var userId = _userManager.GetUserId(User);
            var user = await _userManager.GetUserAsync(User);
            return new PatientDashboardModel
            {
                IsLoading = false,
                ActiveTab = "support",
                PatientName = user?.FirstName ?? User.Identity?.Name?.Split('@')[0] ?? "User",
                PatientId = userId,
                ProfileImage = user?.ProfileImage ?? "https://picsum.photos/seed/patient/100/100",
                Notifications = await _notificationService.GetUserNotificationsAsync(userId) ?? new List<Notification>(),
                VapidPublicKey = _configuration["Vapid:PublicKey"]
            };
        }

        private async Task TouchAgentSessionAsync(string agentId, string? explicitStatus = null)
        {
            var now = DateTime.UtcNow;
            var session = await _context.SupportAgentSessions
                .Where(s => s.AgentId == agentId && s.LogoutAt == null)
                .OrderByDescending(s => s.LoginAt)
                .FirstOrDefaultAsync();

            if (session == null)
            {
                session = new SupportAgentSession
                {
                    AgentId = agentId,
                    LoginAt = now,
                    LastActivityAt = now,
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                    DeviceInfo = Request.Headers["User-Agent"].ToString(),
                    Status = explicitStatus ?? "Online"
                };
                _context.SupportAgentSessions.Add(session);
                await _context.SaveChangesAsync();
                await _auditService.LogAsync(agentId, "LOGIN", "Support agent started session");
            }
            else
            {
                session.LastActivityAt = now;
                session.TotalOnlineMin = (int)Math.Max(0, (now - session.LoginAt).TotalMinutes);
                if (!string.IsNullOrEmpty(explicitStatus)) session.Status = explicitStatus;
                await _context.SaveChangesAsync();
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // SHARED HELPER — fills sidebar counts + agent session ViewBag
        // ─────────────────────────────────────────────────────────────────────
        private async Task PopulateQueueViewBagAsync(string agentId)
        {
            var now   = DateTime.UtcNow;
            var today = now.Date;

            var allTickets = await _context.SupportTickets
                .Include(t => t.SubmittedByUser)
                .Include(t => t.AssignedToAgent)
                .OrderByDescending(t => t.Priority == "Urgent")
                .ThenByDescending(t => t.Priority == "High")
                .ThenBy(t => t.SlaDeadline)
                .ToListAsync();

            var myQueue   = allTickets.Where(t => t.AssignedToAgentId == agentId && t.Status != "Closed").ToList();
            var allOpen   = allTickets.Where(t => t.Status != "Resolved" && t.Status != "Closed").ToList();
            var escalated = allTickets.Where(t => t.IsEscalated && t.Status != "Closed").ToList();
            var resolved  = allTickets.Where(t => t.Status == "Resolved" || t.Status == "Closed").ToList();

            var myFirstResp = allTickets
                .Where(t => t.AssignedToAgentId == agentId && t.FirstResponseAt.HasValue)
                .Select(t => (t.FirstResponseAt!.Value - t.CreatedAt).TotalHours).ToList();

            var myCsat = allTickets
                .Where(t => t.AssignedToAgentId == agentId && t.SatisfactionRating.HasValue)
                .Select(t => (double)t.SatisfactionRating!.Value).ToList();

            var activeSess = await _context.SupportAgentSessions
                .Where(s => s.AgentId == agentId && s.LogoutAt == null)
                .OrderByDescending(s => s.LoginAt).FirstOrDefaultAsync();

            ViewBag.AllTickets         = allTickets;
            ViewBag.MyQueue            = myQueue;
            ViewBag.AllOpen            = allOpen;
            ViewBag.EscalatedList      = escalated;
            ViewBag.ResolvedList       = resolved;
            ViewBag.MyCount            = myQueue.Count;
            ViewBag.OpenCount          = allOpen.Count;
            ViewBag.EscalatedCount     = escalated.Count;
            ViewBag.ResolvedCount      = resolved.Count;
            ViewBag.ResolvedTodayCount = allTickets.Count(t => t.AssignedToAgentId == agentId && t.ResolvedAt.HasValue && t.ResolvedAt.Value.Date == today);
            ViewBag.AvgRespHours       = myFirstResp.Any() ? Math.Round(myFirstResp.Average(), 1) : 0.0;
            ViewBag.CsatScore          = myCsat.Any() ? Math.Round(myCsat.Average(), 1) : 0.0;
            ViewBag.AgentStatus        = activeSess?.Status ?? "Online";
            ViewBag.SlaRiskTickets     = allOpen.Where(t => t.SlaDeadline <= now.AddHours(2)).Take(5).ToList();
            ViewBag.KnowledgeBase      = await _context.SupportKnowledgeBase.OrderByDescending(k => k.Views).Take(10).ToListAsync();
        }

        // ─────────────────────────────────────────────────────────────────────
        // AGENT PORTAL: /Support/
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> Index(string tab = "my", string? search = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var now       = DateTime.UtcNow;
            var allTickets = (List<SupportTicket>)ViewBag.AllTickets;
            var myQueue    = (List<SupportTicket>)ViewBag.MyQueue;
            var allOpen    = (List<SupportTicket>)ViewBag.AllOpen;
            var escalated  = (List<SupportTicket>)ViewBag.EscalatedList;

            var filtered = tab switch
            {
                "all"       => allOpen,
                "escalated" => escalated,
                "resolved"  => (List<SupportTicket>)ViewBag.ResolvedList,
                _           => myQueue
            };

            if (!string.IsNullOrWhiteSpace(search))
            {
                var q = search.Trim().ToLowerInvariant();
                filtered = filtered.Where(t =>
                    t.TicketNumber.ToLowerInvariant().Contains(q) ||
                    t.Subject.ToLowerInvariant().Contains(q) ||
                    (t.SubmittedByUser?.FullName?.ToLowerInvariant().Contains(q) ?? false) ||
                    t.Category.ToLowerInvariant().Contains(q)).ToList();
            }

            ViewBag.ActiveTab = tab;
            ViewBag.Search    = search;

            return View(filtered);
        }

        // ─────────────────────────────────────────────────────────────────────
        // MY QUEUE: /Support/MyQueue
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> MyQueue(string? search = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var tickets = (List<SupportTicket>)ViewBag.MyQueue;
            if (!string.IsNullOrWhiteSpace(search))
            {
                var q = search.Trim().ToLowerInvariant();
                tickets = tickets.Where(t =>
                    t.TicketNumber.ToLowerInvariant().Contains(q) ||
                    t.Subject.ToLowerInvariant().Contains(q) ||
                    (t.SubmittedByUser?.FullName?.ToLowerInvariant().Contains(q) ?? false)).ToList();
            }
            ViewBag.ActiveTab = "my";
            ViewBag.Search    = search;
            return View(tickets);
        }

        // ─────────────────────────────────────────────────────────────────────
        // ALL OPEN: /Support/AllOpen
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> AllOpen(string? search = null, string? category = null, string? priority = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var tickets = (List<SupportTicket>)ViewBag.AllOpen;
            if (!string.IsNullOrWhiteSpace(search))
            {
                var q = search.Trim().ToLowerInvariant();
                tickets = tickets.Where(t =>
                    t.TicketNumber.ToLowerInvariant().Contains(q) ||
                    t.Subject.ToLowerInvariant().Contains(q) ||
                    (t.SubmittedByUser?.FullName?.ToLowerInvariant().Contains(q) ?? false)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(category)) tickets = tickets.Where(t => t.Category == category).ToList();
            if (!string.IsNullOrWhiteSpace(priority))  tickets = tickets.Where(t => t.Priority == priority).ToList();

            ViewBag.ActiveTab    = "all";
            ViewBag.Search       = search;
            ViewBag.FilterCat    = category;
            ViewBag.FilterPri    = priority;
            return View(tickets);
        }

        // ─────────────────────────────────────────────────────────────────────
        // ESCALATED: /Support/Escalated
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> Escalated(string? search = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var tickets = (List<SupportTicket>)ViewBag.EscalatedList;
            if (!string.IsNullOrWhiteSpace(search))
            {
                var q = search.Trim().ToLowerInvariant();
                tickets = tickets.Where(t =>
                    t.TicketNumber.ToLowerInvariant().Contains(q) ||
                    t.Subject.ToLowerInvariant().Contains(q) ||
                    (t.SubmittedByUser?.FullName?.ToLowerInvariant().Contains(q) ?? false)).ToList();
            }
            ViewBag.ActiveTab = "escalated";
            ViewBag.Search    = search;
            return View(tickets);
        }

        // ─────────────────────────────────────────────────────────────────────
        // RESOLVED: /Support/Resolved
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> Resolved(string? search = null, string? category = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var tickets = (List<SupportTicket>)ViewBag.ResolvedList;
            if (!string.IsNullOrWhiteSpace(search))
            {
                var q = search.Trim().ToLowerInvariant();
                tickets = tickets.Where(t =>
                    t.TicketNumber.ToLowerInvariant().Contains(q) ||
                    t.Subject.ToLowerInvariant().Contains(q) ||
                    (t.SubmittedByUser?.FullName?.ToLowerInvariant().Contains(q) ?? false)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(category)) tickets = tickets.Where(t => t.Category == category).ToList();

            ViewBag.ActiveTab = "resolved";
            ViewBag.Search    = search;
            ViewBag.FilterCat = category;
            return View(tickets);
        }

        // ─────────────────────────────────────────────────────────────────────
        // SEARCH TICKETS: /Support/SearchTickets
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> SearchTickets(
            string? q = null,
            string? category = null,
            string? priority = null,
            string? status = null,
            string? userRole = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            var now = DateTime.UtcNow;

            var query = _context.SupportTickets
                .Include(t => t.SubmittedByUser)
                .Include(t => t.AssignedToAgent)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(q))
            {
                var lower = q.Trim().ToLowerInvariant();
                query = query.Where(t =>
                    t.TicketNumber.ToLower().Contains(lower) ||
                    t.Subject.ToLower().Contains(lower) ||
                    (t.SubmittedByUser != null && t.SubmittedByUser.Email != null && t.SubmittedByUser.Email.ToLower().Contains(lower)) ||
                    (t.SubmittedByUser != null && (t.SubmittedByUser.FirstName + " " + t.SubmittedByUser.LastName).ToLower().Contains(lower)));
            }
            if (!string.IsNullOrWhiteSpace(category))  query = query.Where(t => t.Category == category);
            if (!string.IsNullOrWhiteSpace(priority))   query = query.Where(t => t.Priority == priority);
            if (!string.IsNullOrWhiteSpace(status))     query = query.Where(t => t.Status == status);
            if (!string.IsNullOrWhiteSpace(userRole))   query = query.Where(t => t.UserRole == userRole);

            var results = await query
                .OrderByDescending(t => t.CreatedAt)
                .Take(100)
                .ToListAsync();

            // Sidebar counts
            var allTickets = await _context.SupportTickets
                .Include(t => t.SubmittedByUser)
                .ToListAsync();
            var myQueue   = allTickets.Where(t => t.AssignedToAgentId == agentId && t.Status != "Closed").ToList();
            var allOpen   = allTickets.Where(t => t.Status != "Resolved" && t.Status != "Closed").ToList();
            var escalated = allTickets.Where(t => t.IsEscalated && t.Status != "Closed").ToList();

            var activeSess = await _context.SupportAgentSessions
                .Where(s => s.AgentId == agentId && s.LogoutAt == null)
                .OrderByDescending(s => s.LoginAt).FirstOrDefaultAsync();

            ViewBag.Q        = q;
            ViewBag.Category = category;
            ViewBag.Priority = priority;
            ViewBag.Status   = status;
            ViewBag.UserRole = userRole;
            ViewBag.Results  = results;
            ViewBag.MyCount  = myQueue.Count;
            ViewBag.OpenCount = allOpen.Count;
            ViewBag.EscalatedCount = escalated.Count;
            ViewBag.AgentStatus    = activeSess?.Status ?? "Online";
            ViewBag.SlaRiskTickets = allOpen.Where(t => t.SlaDeadline <= now.AddHours(2)).Take(5).ToList();
            ViewBag.ActiveTab      = "search";

            return View();
        }

        // ─────────────────────────────────────────────────────────────────────
        // KNOWLEDGE BASE: /Support/KnowledgeBase
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> KnowledgeBase(string? q = null, string? cat = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            var now = DateTime.UtcNow;

            var kbQuery = _context.SupportKnowledgeBase.AsQueryable();
            if (!string.IsNullOrWhiteSpace(cat)) kbQuery = kbQuery.Where(k => k.Category == cat);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var lower = q.Trim().ToLowerInvariant();
                kbQuery = kbQuery.Where(k =>
                    k.Title.ToLower().Contains(lower) ||
                    k.Content.ToLower().Contains(lower) ||
                    k.Category.ToLower().Contains(lower));
            }
            var articles  = await kbQuery.OrderByDescending(k => k.Views).ToListAsync();
            var allCats   = await _context.SupportKnowledgeBase.Select(k => k.Category).Distinct().OrderBy(c => c).ToListAsync();

            // Sidebar counts
            var allTickets = await _context.SupportTickets.ToListAsync();
            var myQueue    = allTickets.Where(t => t.AssignedToAgentId == agentId && t.Status != "Closed").ToList();
            var allOpen    = allTickets.Where(t => t.Status != "Resolved" && t.Status != "Closed").ToList();
            var escalated  = allTickets.Where(t => t.IsEscalated && t.Status != "Closed").ToList();

            var activeSess = await _context.SupportAgentSessions
                .Where(s => s.AgentId == agentId && s.LogoutAt == null)
                .OrderByDescending(s => s.LoginAt).FirstOrDefaultAsync();

            ViewBag.Articles       = articles;
            ViewBag.AllCategories  = allCats;
            ViewBag.Q              = q;
            ViewBag.Cat            = cat;
            ViewBag.MyCount        = myQueue.Count;
            ViewBag.OpenCount      = allOpen.Count;
            ViewBag.EscalatedCount = escalated.Count;
            ViewBag.AgentStatus    = activeSess?.Status ?? "Online";
            ViewBag.SlaRiskTickets = allOpen.Where(t => t.SlaDeadline <= now.AddHours(2)).Take(5).ToList();
            ViewBag.ActiveTab      = "kb";

            return View();
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetAgentStatus(string status)
        {
            var agentId = _userManager.GetUserId(User)!;
            var allowed = new[] { "Online", "Away", "Busy", "Offline" };
            if (!allowed.Contains(status)) status = "Online";

            await TouchAgentSessionAsync(agentId, status);
            if (status == "Offline")
            {
                var sess = await _context.SupportAgentSessions
                    .Where(s => s.AgentId == agentId && s.LogoutAt == null)
                    .OrderByDescending(s => s.LoginAt)
                    .FirstOrDefaultAsync();
                if (sess != null)
                {
                    sess.LogoutAt = DateTime.UtcNow;
                    await _context.SaveChangesAsync();
                }
                await _auditService.LogAsync(agentId, "LOGOUT", "Agent switched status to Offline");
            }

            return RedirectToAction(nameof(Index));
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> Ticket(int id)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);

            var ticket = await _context.SupportTickets
                .Include(t => t.SubmittedByUser)
                .Include(t => t.AssignedToAgent)
                .Include(t => t.Replies.OrderBy(r => r.CreatedAt))
                    .ThenInclude(r => r.Sender)
                .FirstOrDefaultAsync(t => t.Id == id);

            if (ticket == null) return NotFound();

            await _auditService.LogAsync(agentId, "TICKET_OPEN", $"Opened {ticket.TicketNumber}", ticket.Id, ticket.SubmittedByUserId);

            var agents = await _userManager.GetUsersInRoleAsync("SupportAgent");
            var perm = await _ticketService.GetOrCreateAgentPermissionAsync(agentId);
            var userHistoryCount = await _context.SupportTickets.CountAsync(t => t.SubmittedByUserId == ticket.SubmittedByUserId);

            ViewBag.Agents = agents;
            ViewBag.Permissions = perm;
            ViewBag.UserTicketCount = userHistoryCount;
            ViewBag.Refunds = await _context.SupportRefundLogs.Where(r => r.TicketId == id).OrderByDescending(r => r.CreatedAt).ToListAsync();

            return View(ticket);
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reply(int ticketId, string message, bool isInternal = false)
        {
            if (string.IsNullOrWhiteSpace(message)) return RedirectToAction(nameof(Ticket), new { id = ticketId });
            var agentId = _userManager.GetUserId(User)!;
            var perm = await _ticketService.GetOrCreateAgentPermissionAsync(agentId);

            if (!isInternal && !perm.CanReplyToUser && !User.IsInRole("Admin"))
            {
                TempData["ErrorMessage"] = "Permission denied: Your ability to reply to users has been revoked by Admin.";
                return RedirectToAction(nameof(Ticket), new { id = ticketId });
            }
            if (isInternal && !perm.CanAddInternalNotes && !User.IsInRole("Admin"))
            {
                TempData["ErrorMessage"] = "Permission denied: Internal notes are disabled for your account.";
                return RedirectToAction(nameof(Ticket), new { id = ticketId });
            }

            var role = User.IsInRole("Admin") ? "Admin" : "Agent";
            await _ticketService.AddReplyAsync(ticketId, agentId, role, message.Trim(), isInternal);
            await TouchAgentSessionAsync(agentId);

            return RedirectToAction(nameof(Ticket), new { id = ticketId });
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateStatus(int ticketId, string status)
        {
            var agentId = _userManager.GetUserId(User)!;
            var perm = await _ticketService.GetOrCreateAgentPermissionAsync(agentId);
            if (!perm.CanChangeStatus && !User.IsInRole("Admin"))
            {
                TempData["ErrorMessage"] = "Permission denied: Status change is disabled for your account.";
                return RedirectToAction(nameof(Ticket), new { id = ticketId });
            }

            await _ticketService.UpdateStatusAsync(ticketId, agentId, User.IsInRole("Admin") ? "Admin" : "Agent", status);
            TempData["SuccessMessage"] = $"Ticket status updated to {status}.";
            return RedirectToAction(nameof(Ticket), new { id = ticketId });
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdatePriority(int ticketId, string priority)
        {
            var agentId = _userManager.GetUserId(User)!;
            await _ticketService.UpdatePriorityAsync(ticketId, agentId, priority);
            TempData["SuccessMessage"] = $"Ticket priority updated to {priority}.";
            return RedirectToAction(nameof(Ticket), new { id = ticketId });
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AssignAgent(int ticketId, string assignToAgentId)
        {
            var actorId = _userManager.GetUserId(User)!;
            var ticket = await _context.SupportTickets.FindAsync(ticketId);
            if (ticket == null) return NotFound();

            var oldAgent = ticket.AssignedToAgentId;
            ticket.AssignedToAgentId = assignToAgentId;
            ticket.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            await _auditService.LogAsync(actorId, "TICKET_ASSIGNED", $"Assigned {ticket.TicketNumber}", ticketId, ticket.SubmittedByUserId, oldAgent, assignToAgentId);
            TempData["SuccessMessage"] = "Ticket reassigned successfully.";
            return RedirectToAction(nameof(Ticket), new { id = ticketId });
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Escalate(int ticketId, string reason)
        {
            var agentId = _userManager.GetUserId(User)!;
            var perm = await _ticketService.GetOrCreateAgentPermissionAsync(agentId);
            if (!perm.CanEscalateToAdmin && !User.IsInRole("Admin"))
            {
                TempData["ErrorMessage"] = "Permission denied: Escalation disabled.";
                return RedirectToAction(nameof(Ticket), new { id = ticketId });
            }

            await _ticketService.EscalateTicketAsync(ticketId, agentId, string.IsNullOrWhiteSpace(reason) ? "Escalated by agent" : reason.Trim());
            TempData["SuccessMessage"] = "Ticket escalated to Admin Surveillance.";
            return RedirectToAction(nameof(Ticket), new { id = ticketId });
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> InitiateRefund(int ticketId, decimal amount, string reason, int? orderId, int? appointmentId)
        {
            var agentId = _userManager.GetUserId(User)!;
            if (amount <= 0 || string.IsNullOrWhiteSpace(reason))
            {
                TempData["ErrorMessage"] = "Valid refund amount and reason are required.";
                return RedirectToAction(nameof(Ticket), new { id = ticketId });
            }

            var (ok, msg) = await _ticketService.InitiateRefundAsync(ticketId, agentId, amount, reason.Trim(), orderId, appointmentId);
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Ticket), new { id = ticketId });
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MergeTicket(int ticketId, string targetTicketNumber)
        {
            var agentId = _userManager.GetUserId(User)!;
            var source = await _context.SupportTickets.FindAsync(ticketId);
            var target = await _context.SupportTickets.FirstOrDefaultAsync(t => t.TicketNumber == targetTicketNumber.Trim());
            if (source == null || target == null || source.Id == target.Id)
            {
                TempData["ErrorMessage"] = "Target ticket not found or invalid.";
                return RedirectToAction(nameof(Ticket), new { id = ticketId });
            }

            source.MergedIntoTicketId = target.Id;
            source.Status = "Closed";
            source.ClosedAt = DateTime.UtcNow;
            _context.SupportTicketReplies.Add(new SupportTicketReply
            {
                TicketId = source.Id,
                SenderId = agentId,
                SenderRole = "System",
                Message = $"Ticket merged into {target.TicketNumber} and closed.",
                IsInternal = false,
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();

            await _auditService.LogAsync(agentId, "TICKET_MERGED", $"Merged {source.TicketNumber} into {target.TicketNumber}", source.Id, source.SubmittedByUserId, null, target.TicketNumber);
            TempData["SuccessMessage"] = $"Ticket merged into {target.TicketNumber}.";
            return RedirectToAction(nameof(Ticket), new { id = target.Id });
        }

        // ─────────────────────────────────────────────────────────────────────
        // PORTAL USER SELF-SERVICE: /Support/MyTickets (Patient/Doctor/Pharmacist/Lab)
        // Each role renders inside its own dashboard layout so the user never
        // leaves their portal context.
        // ─────────────────────────────────────────────────────────────────────
        [HttpGet]
        public async Task<IActionResult> MyTickets()
        {
            var userId = _userManager.GetUserId(User)!;
            var tickets = await _context.SupportTickets
                .Where(t => t.SubmittedByUserId == userId)
                .OrderByDescending(t => t.CreatedAt)
                .ToListAsync();

            ViewBag.KnowledgeBase = await _context.SupportKnowledgeBase
                .Where(k => k.IsPublic)
                .OrderByDescending(k => k.Views)
                .Take(6)
                .ToListAsync();

            ViewBag.Tickets = tickets;

            // Route each role into its own portal layout
            if (User.IsInRole("Doctor"))
                return View("~/Areas/Doctor/Views/Doctor/Support.cshtml");

            if (User.IsInRole("Pharmacist"))
                return View("~/Views/Pharmacy/Support.cshtml");

            if (User.IsInRole("LabAdmin"))
                return View("~/Areas/Lab/Views/Dashboard/Support.cshtml");

            // Patient (default) → patient dashboard layout
            var model = await GetBaseModelAsync();
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitTicket(string category, string? subCategory, string subject, string description, string? relatedEntityType, int? relatedEntityId)
        {
            var userId = _userManager.GetUserId(User)!;
            var userRole = User.IsInRole("Doctor") ? "Doctor"
                : User.IsInRole("Pharmacist") ? "Pharmacist"
                : User.IsInRole("LabAdmin") ? "LabAdmin"
                : "Patient";

            if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(description))
            {
                TempData["ErrorMessage"] = "Subject and description are required.";
                return RedirectToAction(nameof(MyTickets));
            }

            var ticket = await _ticketService.CreateTicketAsync(
                userId, userRole, category ?? "Other", subCategory, subject.Trim(), description.Trim(), relatedEntityType, relatedEntityId);

            TempData["SuccessMessage"] = $"Support ticket {ticket.TicketNumber} submitted successfully.";
            return RedirectToAction(nameof(ViewTicket), new { id = ticket.Id });
        }

        [HttpGet]
        public async Task<IActionResult> ViewTicket(int id)
        {
            var userId = _userManager.GetUserId(User)!;
            var ticket = await _context.SupportTickets
                .Include(t => t.Replies.Where(r => !r.IsInternal).OrderBy(r => r.CreatedAt))
                    .ThenInclude(r => r.Sender)
                .FirstOrDefaultAsync(t => t.Id == id && t.SubmittedByUserId == userId);

            if (ticket == null) return NotFound();

            ViewBag.Ticket = ticket;

            // Route each role into its own portal layout
            if (User.IsInRole("Doctor"))
                return View("~/Areas/Doctor/Views/Doctor/SupportTicket.cshtml");

            if (User.IsInRole("Pharmacist"))
                return View("~/Views/Pharmacy/SupportTicket.cshtml");

            if (User.IsInRole("LabAdmin"))
                return View("~/Areas/Lab/Views/Dashboard/SupportTicket.cshtml");

            // Patient (default) → patient dashboard layout
            var model = await GetBaseModelAsync();
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UserReply(int ticketId, string message)
        {
            var userId = _userManager.GetUserId(User)!;
            var ticket = await _context.SupportTickets.FirstOrDefaultAsync(t => t.Id == ticketId && t.SubmittedByUserId == userId);
            if (ticket == null) return NotFound();

            if (!string.IsNullOrWhiteSpace(message))
            {
                await _ticketService.AddReplyAsync(ticketId, userId, "User", message.Trim(), false);
            }
            return RedirectToAction(nameof(ViewTicket), new { id = ticketId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RateTicket(int ticketId, int rating, string? comment)
        {
            var userId = _userManager.GetUserId(User)!;
            await _ticketService.SubmitSatisfactionAsync(ticketId, userId, rating, comment);
            TempData["SuccessMessage"] = "Thank you for rating your support experience!";
            return RedirectToAction(nameof(ViewTicket), new { id = ticketId });
        }
    }
}

