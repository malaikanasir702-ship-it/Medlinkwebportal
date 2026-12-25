using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.IO;
using System.Text;
using MedLinkPortal.Hubs;
using MedLinkPortal.Models;
using MedLinkPortal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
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
        private readonly IWebHostEnvironment _env;
        private readonly SupportAlertService _alertService;
        private readonly SupportReportService _reportService;
        private readonly IHubContext<SupportHub> _hubContext;

        public SupportController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            SupportTicketService ticketService,
            SupportAuditService auditService,
            INotificationService notificationService,
            IConfiguration configuration,
            IWebHostEnvironment env,
            SupportAlertService alertService,
            SupportReportService reportService,
            IHubContext<SupportHub> hubContext)
        {
            _context = context;
            _userManager = userManager;
            _ticketService = ticketService;
            _auditService = auditService;
            _notificationService = notificationService;
            _configuration = configuration;
            _env = env;
            _alertService = alertService;
            _reportService = reportService;
            _hubContext = hubContext;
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

            var todaysAppts = await _context.Appointments.CountAsync(a => a.AppointmentDate.Date == today);
            var missedAppts = await _context.Appointments.CountAsync(a =>
                a.Status == "Missed" ||
                (a.AppointmentDate.Date < today && (a.Status == "Pending" || a.Status == "Confirmed" || a.Status == "Waiting")));

            var emergencyTriages = await _context.TriageRequests.CountAsync(tr =>
                tr.Status == TriageStatus.Pending || tr.Status == TriageStatus.Escalated || tr.Status == TriageStatus.NoDoctorAvailable);
            var emergencyTickets = allOpen.Count(t => t.Category == "Emergency");

            ViewBag.AllTickets              = allTickets;
            ViewBag.MyQueue                 = myQueue;
            ViewBag.AllOpen                 = allOpen;
            ViewBag.EscalatedList           = escalated;
            ViewBag.ResolvedList            = resolved;
            ViewBag.MyCount                 = myQueue.Count;
            ViewBag.TotalAssignedCount      = allTickets.Count(t => t.AssignedToAgentId == agentId);
            ViewBag.OpenTicketsCount        = allTickets.Count(t => t.Status == "Open");
            ViewBag.InProgressCount         = allTickets.Count(t => t.Status == "InProgress");
            ViewBag.WaitingForResponseCount = allTickets.Count(t => t.Status == "Pending");
            ViewBag.UrgentCasesCount        = allOpen.Count(t => t.Priority == "Urgent" || t.IsEscalated);
            ViewBag.TodaysAppointmentsCount = todaysAppts;
            ViewBag.MissedConsultationsCount = missedAppts;
            ViewBag.EmergencyCount          = emergencyTriages + emergencyTickets;
            ViewBag.OpenCount               = allOpen.Count;
            ViewBag.EscalatedCount          = escalated.Count;
            ViewBag.ResolvedCount           = resolved.Count;
            ViewBag.ResolvedTodayCount      = allTickets.Count(t => t.AssignedToAgentId == agentId && t.ResolvedAt.HasValue && t.ResolvedAt.Value.Date == today);
            ViewBag.AvgRespHours            = myFirstResp.Any() ? Math.Round(myFirstResp.Average(), 1) : 0.0;
            ViewBag.CsatScore               = myCsat.Any() ? Math.Round(myCsat.Average(), 1) : 0.0;
            ViewBag.AgentStatus             = activeSess?.Status ?? "Online";
            ViewBag.SlaRiskTickets          = allOpen.Where(t => t.SlaDeadline <= now.AddHours(2)).Take(5).ToList();
            ViewBag.KnowledgeBase           = await _context.SupportKnowledgeBase.OrderByDescending(k => k.Views).Take(10).ToListAsync();
            ViewBag.Permissions             = await _ticketService.GetOrCreateAgentPermissionAsync(agentId);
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

            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Json(new { success = true, status });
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

        private async Task<(string? Url, string? Type, string? Error)> SaveSupportAttachmentAsync(IFormFile? attachment)
        {
            if (attachment == null || attachment.Length == 0)
                return (null, null, null);

            if (attachment.Length > 10 * 1024 * 1024)
                return (null, null, "Attachment exceeds 10 MB limit.");

            var ext = Path.GetExtension(attachment.FileName).ToLowerInvariant();
            var imageExts = new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp" };
            var docExts = new[] { ".pdf", ".doc", ".docx", ".txt", ".csv" };
            if (!imageExts.Contains(ext) && !docExts.Contains(ext))
                return (null, null, "Unsupported file type. Allowed: JPG, PNG, GIF, WEBP, PDF, DOC, DOCX, TXT, CSV.");

            var uploadsDir = Path.Combine(_env.WebRootPath, "uploads", "support");
            Directory.CreateDirectory(uploadsDir);
            var safeName = $"{Guid.NewGuid():N}{ext}";
            var fullPath = Path.Combine(uploadsDir, safeName);
            using (var stream = new FileStream(fullPath, FileMode.Create))
            {
                await attachment.CopyToAsync(stream);
            }
            return ($"/uploads/support/{safeName}", imageExts.Contains(ext) ? "Image" : "Document", null);
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reply(int ticketId, string? message, bool isInternal = false, IFormFile? attachment = null, string? redirectTo = null)
        {
            if (string.IsNullOrWhiteSpace(message) && (attachment == null || attachment.Length == 0))
                return RedirectToAction(redirectTo == "LiveInbox" ? nameof(LiveInbox) : nameof(Ticket), redirectTo == "LiveInbox" ? new { ticketId } : new { id = ticketId });

            var agentId = _userManager.GetUserId(User)!;
            var perm = await _ticketService.GetOrCreateAgentPermissionAsync(agentId);

            if (!isInternal && !perm.CanReplyToUser && !User.IsInRole("Admin"))
            {
                TempData["ErrorMessage"] = "Permission denied: Your ability to reply to users has been revoked by Admin.";
                return RedirectToAction(redirectTo == "LiveInbox" ? nameof(LiveInbox) : nameof(Ticket), redirectTo == "LiveInbox" ? new { ticketId } : new { id = ticketId });
            }
            if (isInternal && !perm.CanAddInternalNotes && !User.IsInRole("Admin"))
            {
                TempData["ErrorMessage"] = "Permission denied: Internal notes are disabled for your account.";
                return RedirectToAction(redirectTo == "LiveInbox" ? nameof(LiveInbox) : nameof(Ticket), redirectTo == "LiveInbox" ? new { ticketId } : new { id = ticketId });
            }

            var (attachmentUrl, attachmentType, uploadErr) = await SaveSupportAttachmentAsync(attachment);
            if (!string.IsNullOrEmpty(uploadErr))
            {
                TempData["ErrorMessage"] = uploadErr;
                return RedirectToAction(redirectTo == "LiveInbox" ? nameof(LiveInbox) : nameof(Ticket), redirectTo == "LiveInbox" ? new { ticketId } : new { id = ticketId });
            }

            var role = User.IsInRole("Admin") ? "Admin" : "Agent";
            var text = string.IsNullOrWhiteSpace(message) ? $"Sent {(attachmentType ?? "file")}: {attachment?.FileName}" : message.Trim();
            await _ticketService.AddReplyAsync(ticketId, agentId, role, text, isInternal, attachmentUrl, attachmentType);
            await TouchAgentSessionAsync(agentId);

            return RedirectToAction(redirectTo == "LiveInbox" ? nameof(LiveInbox) : nameof(Ticket), redirectTo == "LiveInbox" ? new { ticketId } : new { id = ticketId });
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
        // TRANSFER CHAT / TICKET & KB QUICK REPLY
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TransferTicket(int ticketId, string toAgentId, string? reason, string? redirectTo = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            if (string.IsNullOrWhiteSpace(toAgentId))
            {
                TempData["ErrorMessage"] = "Please select a target agent.";
                return RedirectToAction(redirectTo == "LiveInbox" ? nameof(LiveInbox) : nameof(Ticket), redirectTo == "LiveInbox" ? new { ticketId } : new { id = ticketId });
            }
            await _ticketService.TransferTicketAsync(ticketId, agentId, toAgentId, string.IsNullOrWhiteSpace(reason) ? "Transferred by agent" : reason.Trim());
            TempData["SuccessMessage"] = "Conversation transferred successfully.";
            return RedirectToAction(redirectTo == "LiveInbox" ? nameof(LiveInbox) : nameof(Ticket), redirectTo == "LiveInbox" ? new { ticketId } : new { id = ticketId });
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendKbReply(int ticketId, int kbId, string? redirectTo = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            var kb = await _context.SupportKnowledgeBase.FindAsync(kbId);
            if (kb == null) return NotFound();

            kb.Views += 1;
            await _context.SaveChangesAsync();

            var role = User.IsInRole("Admin") ? "Admin" : "Agent";
            var formatted = $"[{kb.Title}]\n{kb.Content}";
            await _ticketService.AddReplyAsync(ticketId, agentId, role, formatted, false);
            TempData["SuccessMessage"] = $"Sent Knowledge Base answer '{kb.Title}' to patient.";
            return RedirectToAction(redirectTo == "LiveInbox" ? nameof(LiveInbox) : nameof(Ticket), redirectTo == "LiveInbox" ? new { ticketId } : new { id = ticketId });
        }

        // ─────────────────────────────────────────────────────────────────────
        // LIVE CUSTOMER SUPPORT INBOX: /Support/LiveInbox
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> LiveInbox(int? ticketId = null, string? filter = "open")
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var allTickets = (List<SupportTicket>)ViewBag.AllTickets;
            var conversations = filter switch
            {
                "my" => allTickets.Where(t => t.AssignedToAgentId == agentId && t.Status != "Closed").ToList(),
                "closed" => allTickets.Where(t => t.Status == "Resolved" || t.Status == "Closed").ToList(),
                _ => allTickets.Where(t => t.Status != "Closed").ToList()
            };

            SupportTicket? activeTicket = null;
            var targetId = ticketId ?? conversations.FirstOrDefault()?.Id;
            if (targetId.HasValue)
            {
                activeTicket = await _context.SupportTickets
                    .Include(t => t.SubmittedByUser)
                    .Include(t => t.AssignedToAgent)
                    .Include(t => t.Replies.OrderBy(r => r.CreatedAt))
                        .ThenInclude(r => r.Sender)
                    .FirstOrDefaultAsync(t => t.Id == targetId.Value);
            }

            ViewBag.Conversations = conversations;
            ViewBag.ActiveTicket = activeTicket;
            ViewBag.Filter = filter;
            ViewBag.Agents = await _userManager.GetUsersInRoleAsync("SupportAgent");
            ViewBag.AllKbArticles = await _context.SupportKnowledgeBase.OrderBy(k => k.Category).ThenBy(k => k.Title).ToListAsync();
            return View();
        }

        // ─────────────────────────────────────────────────────────────────────
        // PATIENT MANAGEMENT: /Support/Patients & /Support/PatientProfile/{id}
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> Patients(string? q = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var patientUsers = await _userManager.GetUsersInRoleAsync("Patient");
            IEnumerable<Areas.Identity.Pages.Account.ApplicationUser> filtered = patientUsers;

            if (!string.IsNullOrWhiteSpace(q))
            {
                var lower = q.Trim().ToLowerInvariant();
                filtered = filtered.Where(u =>
                    u.Id.ToLowerInvariant().Contains(lower) ||
                    u.FullName.ToLowerInvariant().Contains(lower) ||
                    (u.Email?.ToLowerInvariant().Contains(lower) ?? false) ||
                    (u.PhoneNumber?.ToLowerInvariant().Contains(lower) ?? false));
            }

            var list = filtered.OrderBy(u => u.FirstName).Take(100).ToList();
            ViewBag.Query = q;
            return View(list);
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> PatientProfile(string id)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var patient = await _userManager.FindByIdAsync(id);
            if (patient == null) return NotFound();

            var perm = await _ticketService.GetOrCreateAgentPermissionAsync(agentId);
            bool canViewMedical = User.IsInRole("Admin") || perm.CanViewSensitiveMedicalInfo;

            await _auditService.LogDataAccessAsync(
                agentId,
                id,
                canViewMedical ? "PatientProfile+MedicalRecords" : "PatientProfileBasic",
                "Read",
                "Customer Care Support Verification",
                id,
                isSensitive: canViewMedical);

            var appointments = await _context.Appointments
                .Include(a => a.Doctor)
                .Where(a => a.UserId == id)
                .OrderByDescending(a => a.AppointmentDate)
                .Take(30)
                .ToListAsync();

            var tickets = await _context.SupportTickets
                .Where(t => t.SubmittedByUserId == id)
                .OrderByDescending(t => t.CreatedAt)
                .Take(30)
                .ToListAsync();

            var refunds = await _context.SupportRefundLogs
                .Where(r => r.UserId == id)
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            var pharmacyOrders = await _context.PharmacyOrders
                .Where(o => o.PatientId == id)
                .OrderByDescending(o => o.CreatedAt)
                .Take(20)
                .ToListAsync();

            var labBookings = await _context.LabBookings
                .Where(l => l.PatientId == id)
                .OrderByDescending(l => l.BookingDate)
                .Take(20)
                .ToListAsync();

            var tourismRequests = await _context.MedicalTourismRequests
                .Include(r => r.AssignedPackage)
                .ThenInclude(p => p!.Hospital)
                .Include(r => r.AssignedPackage)
                .ThenInclude(p => p!.Doctor)
                .Where(r => r.UserId == id)
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            var firstSession = await _context.UserSessions
                .Where(s => s.UserId == id)
                .OrderBy(s => s.LoginTime)
                .FirstOrDefaultAsync();

            var pendingAccessReq = await _context.SupportAdminActionRequests
                .AnyAsync(r => r.AgentId == agentId && r.TargetUserId == id && r.ActionType == "MEDICAL_RECORD_ACCESS" && r.Status == "Pending");

            ViewBag.Patient = patient;
            ViewBag.CanViewMedical = canViewMedical;
            ViewBag.PendingAccessReq = pendingAccessReq;
            ViewBag.Appointments = appointments;
            ViewBag.Tickets = tickets;
            ViewBag.Refunds = refunds;
            ViewBag.PharmacyOrders = pharmacyOrders;
            ViewBag.LabBookings = labBookings;
            ViewBag.TourismRequests = tourismRequests;
            ViewBag.RegistrationDate = firstSession?.LoginTime ?? appointments.LastOrDefault()?.CreatedAt;

            if (canViewMedical)
            {
                ViewBag.HealthRecords = await _context.HealthRecords
                    .Where(h => h.UserId == id)
                    .OrderByDescending(h => h.Date)
                    .Take(20)
                    .ToListAsync();
                ViewBag.Prescriptions = await _context.Prescriptions
                    .Where(p => p.PatientId == id)
                    .OrderByDescending(p => p.CreatedAt)
                    .Take(20)
                    .ToListAsync();
            }

            return View();
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RequestAdminAction(string actionType, string? targetUserId, int? relatedEntityId, string reason, string? returnUrl = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            if (string.IsNullOrWhiteSpace(reason))
            {
                TempData["ErrorMessage"] = "Please provide a clear reason for this Admin approval request.";
                return Redirect(returnUrl ?? Url.Action(nameof(Index))!);
            }

            _context.SupportAdminActionRequests.Add(new SupportAdminActionRequest
            {
                AgentId = agentId,
                ActionType = actionType,
                TargetUserId = targetUserId,
                RelatedEntityId = relatedEntityId,
                Reason = reason.Trim(),
                Status = "Pending",
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();

            await _alertService.CreateAlertAsync(
                "ADMIN_ACTION_REQUEST",
                "Warning",
                $"Agent requested Admin approval for {actionType}: {reason.Trim()}",
                agentId);
            await _auditService.LogAsync(agentId, "ADMIN_ACTION_REQUESTED", $"Requested {actionType}: {reason.Trim()}", null, targetUserId);

            TempData["SuccessMessage"] = $"Request ({actionType}) submitted to Admin for approval.";
            return Redirect(returnUrl ?? Url.Action(nameof(Index))!);
        }

        // ─────────────────────────────────────────────────────────────────────
        // APPOINTMENT MANAGEMENT: /Support/Appointments
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> Appointments(string? q = null, string? status = null, string? date = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var query = _context.Appointments
                .Include(a => a.Doctor)
                .Include(a => a.Patient)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(q))
            {
                var lower = q.Trim().ToLowerInvariant();
                if (int.TryParse(q.Trim(), out int apptId))
                {
                    query = query.Where(a => a.Id == apptId || a.PatientName.ToLower().Contains(lower));
                }
                else
                {
                    query = query.Where(a =>
                        a.PatientName.ToLower().Contains(lower) ||
                        a.Email.ToLower().Contains(lower) ||
                        (a.PhoneNumber != null && a.PhoneNumber.ToLower().Contains(lower)) ||
                        (a.Doctor != null && a.Doctor.Name.ToLower().Contains(lower)));
                }
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                if (status == "Missed")
                {
                    var today = DateTime.UtcNow.Date;
                    query = query.Where(a => a.Status == "Missed" || (a.AppointmentDate.Date < today && (a.Status == "Pending" || a.Status == "Confirmed" || a.Status == "Waiting")));
                }
                else
                {
                    query = query.Where(a => a.Status == status);
                }
            }

            if (DateTime.TryParse(date, out var parsedDate))
            {
                query = query.Where(a => a.AppointmentDate.Date == parsedDate.Date);
            }

            var appointments = await query
                .OrderByDescending(a => a.AppointmentDate)
                .Take(120)
                .ToListAsync();

            ViewBag.Q = q;
            ViewBag.Status = status;
            ViewBag.Date = date;
            ViewBag.Doctors = await _context.Doctors.Where(d => !d.IsSuspended).OrderBy(d => d.Name).ToListAsync();
            ViewBag.Patients = await _userManager.GetUsersInRoleAsync("Patient");
            return View(appointments);
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RescheduleAppointment(int appointmentId, DateTime newDate, string newTimeSlot, string? reason)
        {
            var agentId = _userManager.GetUserId(User)!;
            var perm = await _ticketService.GetOrCreateAgentPermissionAsync(agentId);
            if (!perm.CanManageAppointments && !User.IsInRole("Admin"))
            {
                TempData["ErrorMessage"] = "Permission denied: Appointment management is disabled.";
                return RedirectToAction(nameof(Appointments));
            }

            var appt = await _context.Appointments.Include(a => a.Doctor).FirstOrDefaultAsync(a => a.Id == appointmentId);
            if (appt == null) return NotFound();

            var oldVal = $"{appt.AppointmentDate:yyyy-MM-dd} {appt.TimeSlot}";
            appt.AppointmentDate = newDate;
            appt.TimeSlot = newTimeSlot.Trim();
            if (appt.Status == "Missed") appt.Status = "Confirmed";
            await _context.SaveChangesAsync();

            if (!string.IsNullOrEmpty(appt.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    appt.UserId,
                    "Appointment Rescheduled",
                    $"Your appointment #{appt.Id} with Dr. {appt.Doctor?.Name ?? "your doctor"} has been rescheduled to {newDate:MMM dd, yyyy} at {newTimeSlot}.",
                    "calendar",
                    "blue");
            }
            if (!string.IsNullOrEmpty(appt.Doctor?.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    appt.Doctor.UserId,
                    "Appointment Rescheduled by Support",
                    $"Appointment #{appt.Id} for {appt.PatientName} was rescheduled to {newDate:MMM dd, yyyy} at {newTimeSlot}.",
                    "calendar",
                    "blue");
            }

            await _auditService.LogAsync(agentId, "APPOINTMENT_RESCHEDULED", $"Rescheduled Appointment #{appt.Id} ({reason})", null, appt.UserId, oldVal, $"{newDate:yyyy-MM-dd} {newTimeSlot}");
            TempData["SuccessMessage"] = $"Appointment #{appt.Id} rescheduled to {newDate:MMM dd, yyyy} at {newTimeSlot}.";
            return RedirectToAction(nameof(Appointments));
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateAppointmentStatus(int appointmentId, string status, string? reason)
        {
            var agentId = _userManager.GetUserId(User)!;
            var appt = await _context.Appointments.Include(a => a.Doctor).FirstOrDefaultAsync(a => a.Id == appointmentId);
            if (appt == null) return NotFound();

            var oldStatus = appt.Status;
            appt.Status = status;
            await _context.SaveChangesAsync();

            if (!string.IsNullOrEmpty(appt.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    appt.UserId,
                    $"Appointment {status}",
                    $"Your appointment #{appt.Id} status has been updated to {status}.{(string.IsNullOrWhiteSpace(reason) ? "" : $" Note: {reason.Trim()}")}",
                    "calendar",
                    status == "Cancelled" ? "red" : "blue");
            }
            if (!string.IsNullOrEmpty(appt.Doctor?.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    appt.Doctor.UserId,
                    $"Appointment #{appt.Id} {status}",
                    $"Appointment #{appt.Id} for {appt.PatientName} was marked as {status} by Support.",
                    "calendar",
                    status == "Cancelled" ? "red" : "blue");
            }

            await _auditService.LogAsync(agentId, "APPOINTMENT_STATUS_CHANGED", $"Appointment #{appt.Id} status {oldStatus} -> {status}. {reason}", null, appt.UserId, oldStatus, status);
            TempData["SuccessMessage"] = $"Appointment #{appt.Id} marked as {status}.";
            return RedirectToAction(nameof(Appointments));
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> BookAppointmentForPatient(string patientUserId, int doctorId, DateTime appointmentDate, string timeSlot, string consultationType, string? notes)
        {
            var agentId = _userManager.GetUserId(User)!;
            var patient = await _userManager.FindByIdAsync(patientUserId);
            var doctor = await _context.Doctors.FindAsync(doctorId);
            if (patient == null || doctor == null)
            {
                TempData["ErrorMessage"] = "Invalid patient or doctor selected.";
                return RedirectToAction(nameof(Appointments));
            }

            var appt = new Appointment
            {
                UserId = patient.Id,
                PatientName = patient.FullName,
                Email = patient.Email ?? "",
                PhoneNumber = patient.PhoneNumber,
                DoctorId = doctor.Id,
                AppointmentDate = appointmentDate,
                TimeSlot = timeSlot.Trim(),
                ConsultationType = string.IsNullOrWhiteSpace(consultationType) ? "Video" : consultationType,
                Notes = $"[Booked by Support Agent] {notes}".Trim(),
                Status = "Confirmed",
                CreatedAt = DateTime.UtcNow
            };
            _context.Appointments.Add(appt);
            await _context.SaveChangesAsync();

            await _notificationService.CreateAndSendNotificationAsync(
                patient.Id,
                "New Appointment Confirmed",
                $"Support booked an appointment (#{appt.Id}) with Dr. {doctor.Name} for {appointmentDate:MMM dd, yyyy} at {timeSlot}.",
                "calendar",
                "emerald");
            if (!string.IsNullOrEmpty(doctor.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    doctor.UserId,
                    "New Appointment Assigned",
                    $"Support booked appointment #{appt.Id} for {patient.FullName} on {appointmentDate:MMM dd, yyyy} at {timeSlot}.",
                    "calendar",
                    "emerald");
            }

            await _auditService.LogAsync(agentId, "APPOINTMENT_BOOKED", $"Booked Appointment #{appt.Id} for {patient.FullName} with Dr. {doctor.Name}", null, patient.Id);
            TempData["SuccessMessage"] = $"Appointment #{appt.Id} booked for {patient.FullName} with Dr. {doctor.Name}.";
            return RedirectToAction(nameof(Appointments));
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> HandleDoctorUnavailable(int appointmentId, int? alternativeDoctorId, string reason)
        {
            var agentId = _userManager.GetUserId(User)!;
            var appt = await _context.Appointments.Include(a => a.Doctor).FirstOrDefaultAsync(a => a.Id == appointmentId);
            if (appt == null) return NotFound();

            var oldDoc = appt.Doctor?.Name ?? "Unknown";
            var oldDocUserId = appt.Doctor?.UserId;
            if (alternativeDoctorId.HasValue)
            {
                var altDoc = await _context.Doctors.FindAsync(alternativeDoctorId.Value);
                if (altDoc != null)
                {
                    appt.DoctorId = altDoc.Id;
                    appt.Notes = $"{appt.Notes} [Reassigned from {oldDoc} due to unavailability: {reason}]".Trim();
                    await _context.SaveChangesAsync();

                    if (!string.IsNullOrEmpty(appt.UserId))
                    {
                        await _notificationService.CreateAndSendNotificationAsync(
                            appt.UserId,
                            "Doctor Reassigned",
                            $"Your appointment #{appt.Id} ({appt.AppointmentDate:MMM dd, yyyy} at {appt.TimeSlot}) was reassigned from Dr. {oldDoc} to Dr. {altDoc.Name}.",
                            "user-check",
                            "blue");
                    }
                    if (!string.IsNullOrEmpty(altDoc.UserId))
                    {
                        await _notificationService.CreateAndSendNotificationAsync(
                            altDoc.UserId,
                            "New Reassigned Appointment",
                            $"Appointment #{appt.Id} for {appt.PatientName} ({appt.AppointmentDate:MMM dd, yyyy} at {appt.TimeSlot}) has been reassigned to you.",
                            "user-check",
                            "blue");
                    }
                    if (!string.IsNullOrEmpty(oldDocUserId))
                    {
                        await _notificationService.CreateAndSendNotificationAsync(
                            oldDocUserId,
                            "Appointment Reassigned",
                            $"Appointment #{appt.Id} for {appt.PatientName} was reassigned to Dr. {altDoc.Name}.",
                            "info",
                            "amber");
                    }

                    await _auditService.LogAsync(agentId, "DOCTOR_REASSIGNED", $"Reassigned Appt #{appt.Id} from {oldDoc} to {altDoc.Name}: {reason}", null, appt.UserId);
                    TempData["SuccessMessage"] = $"Appointment #{appt.Id} reassigned to Dr. {altDoc.Name}.";
                    return RedirectToAction(nameof(Appointments));
                }
            }

            await _alertService.CreateAlertAsync("DOCTOR_UNAVAILABLE", "Warning", $"Doctor {oldDoc} unavailable for Appt #{appt.Id}: {reason}", agentId);
            await _auditService.LogAsync(agentId, "DOCTOR_UNAVAILABLE_REPORTED", $"Reported {oldDoc} unavailable for Appt #{appt.Id}: {reason}", null, appt.UserId);
            TempData["SuccessMessage"] = $"Doctor unavailability logged and Admin notified for Appointment #{appt.Id}.";
            return RedirectToAction(nameof(Appointments));
        }

        // ─────────────────────────────────────────────────────────────────────
        // DOCTOR COORDINATION: /Support/Doctors
        // (Strictly NO diagnosis or treatment modification allowed)
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> Doctors(string? q = null, string? specialty = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var query = _context.Doctors.AsQueryable();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var lower = q.Trim().ToLowerInvariant();
                query = query.Where(d =>
                    d.Name.ToLower().Contains(lower) ||
                    d.Specialty.ToLower().Contains(lower) ||
                    (d.ClinicName != null && d.ClinicName.ToLower().Contains(lower)) ||
                    (d.PmdcRegistrationNumber != null && d.PmdcRegistrationNumber.ToLower().Contains(lower)));
            }
            if (!string.IsNullOrWhiteSpace(specialty))
            {
                query = query.Where(d => d.Specialty == specialty);
            }

            var doctors = await query.OrderByDescending(d => d.Online).ThenBy(d => d.Name).Take(80).ToListAsync();
            var today = DateTime.UtcNow.Date;
            var todayAppts = await _context.Appointments
                .Where(a => a.AppointmentDate.Date == today)
                .ToListAsync();

            ViewBag.Q = q;
            ViewBag.Specialty = specialty;
            ViewBag.Specialties = await _context.Doctors.Select(d => d.Specialty).Distinct().OrderBy(s => s).ToListAsync();
            ViewBag.TodayAppointments = todayAppts;
            return View(doctors);
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ContactDoctor(int doctorId, string subject, string message)
        {
            var agentId = _userManager.GetUserId(User)!;
            var doc = await _context.Doctors.FindAsync(doctorId);
            if (doc == null) return NotFound();

            if (!string.IsNullOrEmpty(doc.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    doc.UserId,
                    $"Support Coordination: {subject}",
                    message,
                    "headset",
                    "blue");
            }
            await _auditService.LogAsync(agentId, "DOCTOR_CONTACTED", $"Contacted Dr. {doc.Name}: {subject}", null, doc.UserId);
            TempData["SuccessMessage"] = $"Coordination message sent to Dr. {doc.Name}.";
            return RedirectToAction(nameof(Doctors));
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReportDoctorUnavailability(int doctorId, string reason)
        {
            var agentId = _userManager.GetUserId(User)!;
            var doc = await _context.Doctors.FindAsync(doctorId);
            if (doc == null) return NotFound();

            await _alertService.CreateAlertAsync(
                "DOCTOR_UNAVAILABLE",
                "Warning",
                $"Support Agent reported Dr. {doc.Name} (#{doc.Id}) unavailable: {reason}",
                agentId);
            await _auditService.LogAsync(agentId, "DOCTOR_UNAVAILABLE_REPORTED", $"Reported Dr. {doc.Name} unavailable: {reason}", null, doc.UserId);
            TempData["SuccessMessage"] = $"Unavailability report for Dr. {doc.Name} sent to Admin.";
            return RedirectToAction(nameof(Doctors));
        }

        // ─────────────────────────────────────────────────────────────────────
        // PAYMENT & REFUND SUPPORT: /Support/Payments
        // (ONLY Admin can approve refunds!)
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> Payments(string? q = null, string? filter = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var refunds = await _context.SupportRefundLogs
                .Include(r => r.User)
                .Include(r => r.Agent)
                .Include(r => r.Ticket)
                .OrderByDescending(r => r.CreatedAt)
                .Take(100)
                .ToListAsync();

            var appointments = await _context.Appointments
                .Include(a => a.Doctor)
                .Include(a => a.Patient)
                .OrderByDescending(a => a.CreatedAt)
                .Take(80)
                .ToListAsync();

            var walletTx = await _context.WalletTransactions
                .Include(w => w.Doctor)
                .OrderByDescending(w => w.TransactionDate)
                .Take(60)
                .ToListAsync();

            var pharmacyOrders = await _context.PharmacyOrders
                .Include(p => p.Patient)
                .OrderByDescending(p => p.CreatedAt)
                .Take(60)
                .ToListAsync();

            if (!string.IsNullOrWhiteSpace(q))
            {
                var lower = q.Trim().ToLowerInvariant();
                refunds = refunds.Where(r => (r.User?.FullName?.ToLowerInvariant().Contains(lower) ?? false) || r.Reason.ToLowerInvariant().Contains(lower) || r.Id.ToString() == q.Trim()).ToList();
                appointments = appointments.Where(a => a.PatientName.ToLowerInvariant().Contains(lower) || (a.StripeSessionId?.ToLowerInvariant().Contains(lower) ?? false) || a.Id.ToString() == q.Trim()).ToList();
                walletTx = walletTx.Where(w => (w.Description?.ToLowerInvariant().Contains(lower) ?? false) || w.Id.ToString() == q.Trim()).ToList();
            }

            if (filter == "failed")
            {
                walletTx = walletTx.Where(w => w.Status == "Failed").ToList();
                appointments = appointments.Where(a => string.IsNullOrEmpty(a.StripeSessionId) && a.Status == "Pending").ToList();
            }

            ViewBag.Q = q;
            ViewBag.Filter = filter;
            ViewBag.Refunds = refunds;
            ViewBag.Appointments = appointments;
            ViewBag.WalletTransactions = walletTx;
            ViewBag.PharmacyOrders = pharmacyOrders;
            ViewBag.Tickets = await _context.SupportTickets.OrderByDescending(t => t.CreatedAt).Take(50).ToListAsync();
            ViewBag.Patients = await _userManager.GetUsersInRoleAsync("Patient");
            return View();
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitRefundFromPayments(int? ticketId, string userId, decimal amount, string reason, int? orderId, int? appointmentId)
        {
            var agentId = _userManager.GetUserId(User)!;
            if (amount <= 0 || string.IsNullOrWhiteSpace(reason) || string.IsNullOrWhiteSpace(userId))
            {
                TempData["ErrorMessage"] = "Patient, valid amount, and reason are required.";
                return RedirectToAction(nameof(Payments));
            }

            int resolvedTicketId;
            if (ticketId.HasValue && ticketId.Value > 0)
            {
                resolvedTicketId = ticketId.Value;
            }
            else
            {
                var ticket = await _ticketService.CreateTicketAsync(
                    userId, "Patient", "Payment", "Refund Request",
                    $"Refund Request: Rs. {amount:N0}",
                    reason.Trim(),
                    appointmentId.HasValue ? "Appointment" : (orderId.HasValue ? "Order" : null),
                    appointmentId ?? orderId);
                resolvedTicketId = ticket.Id;
            }

            var (ok, msg) = await _ticketService.InitiateRefundAsync(resolvedTicketId, agentId, amount, reason.Trim(), orderId, appointmentId);
            TempData[ok ? "SuccessMessage" : "ErrorMessage"] = msg;
            return RedirectToAction(nameof(Payments));
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> ExportPaymentsCsv()
        {
            var agentId = _userManager.GetUserId(User)!;
            await _auditService.LogAsync(agentId, "PAYMENT_REPORT_EXPORTED", "Agent exported Payment & Refund CSV report");

            var refunds = await _context.SupportRefundLogs
                .Include(r => r.User)
                .Include(r => r.Agent)
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            var sb = new StringBuilder();
            sb.AppendLine("RefundId,DateUTC,Patient,Agent,AmountPKR,Status,AdminApprovalRequired,ApprovedAt,Reason");
            string Esc(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
            foreach (var r in refunds)
            {
                sb.AppendLine(string.Join(",",
                    r.Id,
                    Esc(r.CreatedAt.ToString("yyyy-MM-dd HH:mm")),
                    Esc(r.User?.FullName ?? r.UserId),
                    Esc(r.Agent?.FullName ?? r.AgentId),
                    r.Amount,
                    Esc(r.Status),
                    r.AdminApprovalRequired ? "YES" : "NO",
                    Esc(r.ApprovedAt?.ToString("yyyy-MM-dd HH:mm") ?? ""),
                    Esc(r.Reason)));
            }
            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", $"MedLink_Payments_Refunds_{DateTime.UtcNow:yyyyMMdd}.csv");
        }

        // ─────────────────────────────────────────────────────────────────────
        // EMERGENCY SUPPORT: /Support/Emergencies
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> Emergencies()
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var triages = await _context.TriageRequests
                .Include(t => t.Patient)
                .OrderByDescending(t => t.CreatedAt)
                .Take(50)
                .ToListAsync();

            var emergencyTickets = await _context.SupportTickets
                .Include(t => t.SubmittedByUser)
                .Where(t => t.Category == "Emergency" || t.Priority == "Urgent")
                .OrderByDescending(t => t.CreatedAt)
                .Take(40)
                .ToListAsync();

            var patientIds = triages.Select(t => t.PatientUserId).Distinct().ToList();
            var familyLinks = await _context.FamilyLinks
                .Include(f => f.MemberUser)
                .Where(f => patientIds.Contains(f.RequesterId))
                .ToListAsync();
            var consents = await _context.ConsentRecords
                .Where(c => patientIds.Contains(c.PatientUserId) && c.IsGranted)
                .ToListAsync();

            ViewBag.Triages = triages;
            ViewBag.EmergencyTickets = emergencyTickets;
            ViewBag.FamilyLinks = familyLinks;
            ViewBag.Consents = consents;
            return View();
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EscalateEmergency(int? triageId, int? ticketId, string notes)
        {
            var agentId = _userManager.GetUserId(User)!;
            if (triageId.HasValue)
            {
                var tr = await _context.TriageRequests.FindAsync(triageId.Value);
                if (tr != null)
                {
                    tr.Status = TriageStatus.Escalated;
                    tr.EscalationCount += 1;
                    await _context.SaveChangesAsync();
                }
            }
            if (ticketId.HasValue)
            {
                await _ticketService.EscalateTicketAsync(ticketId.Value, agentId, $"EMERGENCY ESCALATION: {notes}");
            }

            await _alertService.CreateAlertAsync(
                "MEDICAL_EMERGENCY",
                "Critical",
                $"Agent escalated emergency (Triage #{triageId}, Ticket #{ticketId}) to Emergency Response Team: {notes}",
                agentId,
                ticketId);
            await _auditService.LogAsync(agentId, "EMERGENCY_ESCALATED", $"Escalated emergency to Emergency Response Team: {notes}", ticketId);

            TempData["SuccessMessage"] = "Emergency escalated to Emergency Response Team & Admin immediately.";
            return RedirectToAction(nameof(Emergencies));
        }

        // ─────────────────────────────────────────────────────────────────────
        // AGENT PERFORMANCE & REPORTS: /Support/Performance
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> Performance(int days = 7)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var allReports = await _reportService.GetAgentPerformanceAsync(days);
            var myReport = allReports.FirstOrDefault(r => r.AgentId == agentId);

            var since = DateTime.UtcNow.AddDays(-days);
            var myTickets = await _context.SupportTickets
                .Where(t => t.AssignedToAgentId == agentId && t.CreatedAt >= since)
                .ToListAsync();

            var activityLogs = await _context.SupportAgentAuditLogs
                .Where(l => l.AgentId == agentId)
                .OrderByDescending(l => l.Timestamp)
                .Take(100)
                .ToListAsync();

            ViewBag.Days = days;
            ViewBag.MyReport = myReport;
            ViewBag.PendingCount = myTickets.Count(t => t.Status == "Open" || t.Status == "Pending" || t.Status == "InProgress");
            ViewBag.EscalatedCountPeriod = myTickets.Count(t => t.IsEscalated);
            ViewBag.ActivityLogs = activityLogs;
            return View();
        }

        // ─────────────────────────────────────────────────────────────────────
        // LIVE AGENT ACTIVITY HEARTBEAT (Surveillance)
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        public async Task<IActionResult> UpdateAgentActivity(string route, int? ticketId = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            var sess = await _context.SupportAgentSessions
                .Where(s => s.AgentId == agentId && s.LogoutAt == null)
                .OrderByDescending(s => s.LoginAt)
                .FirstOrDefaultAsync();

            if (sess != null)
            {
                sess.LastActivityAt = DateTime.UtcNow;
                sess.CurrentRoute = route?.Length > 180 ? route[..180] : route;
                sess.CurrentTicketId = ticketId;
                sess.TotalOnlineMin = (int)Math.Max(0, (DateTime.UtcNow - sess.LoginAt).TotalMinutes);
                if (sess.MonitoringConsentAcceptedAt == null) sess.MonitoringConsentAcceptedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync();

                try
                {
                    await _hubContext.Clients.Group("SupportAdmins").SendAsync("AgentActivityUpdated", new
                    {
                        agentId,
                        route = sess.CurrentRoute,
                        ticketId,
                        status = sess.Status,
                        lastActivityAt = sess.LastActivityAt
                    });
                }
                catch { }
            }
            return Ok(new { ok = true });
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

        // ─────────────────────────────────────────────────────────────────────
        // LAB & PHARMACY OPERATIONS: /Support/OrdersAndLabs
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> OrdersAndLabs(string? q = null, string tab = "orders")
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var orders = await _context.PharmacyOrders
                .Include(o => o.Patient)
                .OrderByDescending(o => o.CreatedAt)
                .Take(80)
                .ToListAsync();

            var labs = await _context.LabBookings
                .Include(b => b.Laboratory)
                .Include(b => b.Patient)
                .OrderByDescending(b => b.BookingDate)
                .Take(80)
                .ToListAsync();

            if (!string.IsNullOrWhiteSpace(q))
            {
                var lower = q.Trim().ToLowerInvariant();
                orders = orders.Where(o =>
                    o.Id.ToString() == q.Trim() ||
                    (o.Patient?.FullName?.ToLowerInvariant().Contains(lower) ?? false) ||
                    o.PaymentStatus.ToLowerInvariant().Contains(lower) ||
                    o.Status.ToString().ToLowerInvariant().Contains(lower)).ToList();

                labs = labs.Where(b =>
                    b.Id.ToString() == q.Trim() ||
                    (b.Patient?.FullName?.ToLowerInvariant().Contains(lower) ?? false) ||
                    (b.Laboratory?.Name?.ToLowerInvariant().Contains(lower) ?? false) ||
                    b.Status.ToString().ToLowerInvariant().Contains(lower)).ToList();
            }

            ViewBag.Q = q;
            ViewBag.Tab = tab;
            ViewBag.Orders = orders;
            ViewBag.LabBookings = labs;
            return View();
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelPharmacyOrder(int orderId, string reason)
        {
            var agentId = _userManager.GetUserId(User)!;
            var perm = await _ticketService.GetOrCreateAgentPermissionAsync(agentId);
            if (!perm.CanCancelOrders && !User.IsInRole("Admin"))
            {
                TempData["ErrorMessage"] = "Permission denied: Order cancellation is disabled for your account.";
                return RedirectToAction(nameof(OrdersAndLabs), new { tab = "orders" });
            }

            var order = await _context.PharmacyOrders.FindAsync(orderId);
            if (order == null) return NotFound();

            var oldStatus = order.Status.ToString();
            order.Status = PharmacyOrderStatus.Cancelled;
            order.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            if (!string.IsNullOrEmpty(order.PatientId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    order.PatientId,
                    "Pharmacy Order Cancelled",
                    $"Your pharmacy order #{order.Id} was cancelled by Support.{(string.IsNullOrWhiteSpace(reason) ? "" : $" Reason: {reason.Trim()}")}",
                    "package-x",
                    "red");
            }

            await _auditService.LogAsync(agentId, "PHARMACY_ORDER_CANCELLED", $"Cancelled Pharmacy Order #{order.Id}: {reason}", null, order.PatientId, oldStatus, "Cancelled");
            TempData["SuccessMessage"] = $"Pharmacy Order #{order.Id} cancelled and patient notified.";
            return RedirectToAction(nameof(OrdersAndLabs), new { tab = "orders" });
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateLabBookingStatus(int bookingId, LabBookingStatus status, string? notes)
        {
            var agentId = _userManager.GetUserId(User)!;
            var booking = await _context.LabBookings.Include(b => b.Laboratory).FirstOrDefaultAsync(b => b.Id == bookingId);
            if (booking == null) return NotFound();

            var oldStatus = booking.Status.ToString();
            booking.Status = status;
            await _context.SaveChangesAsync();

            if (!string.IsNullOrEmpty(booking.PatientId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    booking.PatientId,
                    $"Lab Booking #{booking.Id} Update",
                    $"Your lab booking at {booking.Laboratory?.Name ?? "Lab"} is now: {status}.{(string.IsNullOrWhiteSpace(notes) ? "" : $" {notes.Trim()}")}",
                    "flask-conical",
                    "blue");
            }

            await _auditService.LogAsync(agentId, "LAB_BOOKING_UPDATED", $"Lab Booking #{booking.Id} status {oldStatus} -> {status}. {notes}", null, booking.PatientId, oldStatus, status.ToString());
            TempData["SuccessMessage"] = $"Lab Booking #{booking.Id} updated to {status}.";
            return RedirectToAction(nameof(OrdersAndLabs), new { tab = "labs" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitTicket(string category, string? subCategory, string subject, string description, string? relatedEntityType, int? relatedEntityId, IFormFile? attachment = null)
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

            var (attachmentUrl, _, uploadErr) = await SaveSupportAttachmentAsync(attachment);
            if (!string.IsNullOrEmpty(uploadErr))
            {
                TempData["ErrorMessage"] = uploadErr;
                return RedirectToAction(nameof(MyTickets));
            }

            var ticket = await _ticketService.CreateTicketAsync(
                userId, userRole, category ?? "Other", subCategory, subject.Trim(), description.Trim(), relatedEntityType, relatedEntityId, attachmentUrl);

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
        public async Task<IActionResult> UserReply(int ticketId, string? message, IFormFile? attachment = null)
        {
            var userId = _userManager.GetUserId(User)!;
            var ticket = await _context.SupportTickets.FirstOrDefaultAsync(t => t.Id == ticketId && t.SubmittedByUserId == userId);
            if (ticket == null) return NotFound();

            var (attachmentUrl, attachmentType, uploadErr) = await SaveSupportAttachmentAsync(attachment);
            if (!string.IsNullOrEmpty(uploadErr))
            {
                TempData["ErrorMessage"] = uploadErr;
                return RedirectToAction(nameof(ViewTicket), new { id = ticketId });
            }

            if (!string.IsNullOrWhiteSpace(message) || !string.IsNullOrEmpty(attachmentUrl))
            {
                var text = string.IsNullOrWhiteSpace(message) ? $"Sent {(attachmentType ?? "file")}: {attachment?.FileName}" : message.Trim();
                await _ticketService.AddReplyAsync(ticketId, userId, "User", text, false, attachmentUrl, attachmentType);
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

        // ─────────────────────────────────────────────────────────────────────
        // MEDICAL TOURISM SUPPORT: /Support/MedicalTourism & /Support/MedicalTourismCase/{id}
        // ─────────────────────────────────────────────────────────────────────
        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> MedicalTourism(string? q = null, string? pathway = null, string? status = null)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var query = _context.MedicalTourismRequests
                .Include(r => r.AssignedPackage)
                .ThenInclude(p => p!.Hospital)
                .Include(r => r.AssignedPackage)
                .ThenInclude(p => p!.Doctor)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(pathway) && Enum.TryParse<TourismRequestType>(pathway, true, out var pwEnum))
            {
                query = query.Where(r => r.RequestType == pwEnum);
            }

            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<RequestStatus>(status, true, out var stEnum))
            {
                query = query.Where(r => r.Status == stEnum);
            }

            var list = await query
                .OrderByDescending(r => r.CreatedAt)
                .Take(150)
                .ToListAsync();

            var userIds = list.Where(r => !string.IsNullOrEmpty(r.UserId)).Select(r => r.UserId!).Distinct().ToList();
            var usersMap = await _context.Users
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id);

            if (!string.IsNullOrWhiteSpace(q))
            {
                var lower = q.Trim().ToLowerInvariant();
                list = list.Where(r =>
                {
                    usersMap.TryGetValue(r.UserId ?? "", out var u);
                    var uName = u != null ? (!string.IsNullOrWhiteSpace(u.FullName) ? u.FullName : (u.Name ?? u.Email ?? "")) : "";
                    return r.Id.ToString().Contains(lower) ||
                           $"#{r.Id:D5}".ToLowerInvariant().Contains(lower) ||
                           (r.TreatmentType?.ToLowerInvariant().Contains(lower) ?? false) ||
                           (r.PreferredCity?.ToLowerInvariant().Contains(lower) ?? false) ||
                           (r.PreferredCountry?.ToLowerInvariant().Contains(lower) ?? false) ||
                           (r.SourceCountry?.ToLowerInvariant().Contains(lower) ?? false) ||
                           (r.UserId?.ToLowerInvariant().Contains(lower) ?? false) ||
                           uName.ToLowerInvariant().Contains(lower) ||
                           (u?.Email?.ToLowerInvariant().Contains(lower) ?? false);
                }).ToList();
            }

            ViewBag.Query = q;
            ViewBag.Pathway = pathway;
            ViewBag.Status = status;
            ViewBag.PatientUsers = usersMap;
            return View(list);
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpGet]
        public async Task<IActionResult> MedicalTourismCase(int id)
        {
            var agentId = _userManager.GetUserId(User)!;
            await TouchAgentSessionAsync(agentId);
            await PopulateQueueViewBagAsync(agentId);

            var request = await _context.MedicalTourismRequests
                .Include(r => r.AssignedPackage)
                .ThenInclude(p => p!.Hospital)
                .Include(r => r.AssignedPackage)
                .ThenInclude(p => p!.Doctor)
                .Include(r => r.PreArrivalAppointment)
                .FirstOrDefaultAsync(r => r.Id == id);

            if (request == null) return NotFound();

            ApplicationUser? patientUser = null;
            List<SupportTicket> patientTickets = new();
            if (!string.IsNullOrEmpty(request.UserId))
            {
                patientUser = await _userManager.FindByIdAsync(request.UserId);
                patientTickets = await _context.SupportTickets
                    .Where(t => t.SubmittedByUserId == request.UserId)
                    .OrderByDescending(t => t.CreatedAt)
                    .Take(10)
                    .ToListAsync();

                await _auditService.LogDataAccessAsync(
                    agentId,
                    request.UserId,
                    "MedicalTourismCase",
                    "Read",
                    $"Customer Care Tourism Inquiry Support (Case #{id:D5})",
                    id.ToString(),
                    isSensitive: false);
            }

            ViewBag.PatientUser = patientUser;
            ViewBag.PatientTickets = patientTickets;
            return View(request);
        }

        [Authorize(Roles = "SupportAgent,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EscalateTourismToAdmin(int requestId, string reason)
        {
            var agentId = _userManager.GetUserId(User)!;
            var request = await _context.MedicalTourismRequests.FindAsync(requestId);
            if (request == null) return NotFound();

            if (string.IsNullOrWhiteSpace(reason))
            {
                TempData["ErrorMessage"] = "Please provide a clear reason for escalating this tourism case to Admin.";
                return RedirectToAction(nameof(MedicalTourismCase), new { id = requestId });
            }

            _context.SupportAdminActionRequests.Add(new SupportAdminActionRequest
            {
                AgentId = agentId,
                ActionType = "MEDICAL_TOURISM_ESCALATION",
                TargetUserId = request.UserId,
                RelatedEntityId = requestId,
                Reason = reason.Trim(),
                Status = "Pending",
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Case #{requestId:D5} escalated to Admin Medical Tourism Manager.";
            return RedirectToAction(nameof(MedicalTourismCase), new { id = requestId });
        }
    }
}

