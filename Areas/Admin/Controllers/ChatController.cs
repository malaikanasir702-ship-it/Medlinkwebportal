using MedLinkPortal.Models;
using MedLinkPortal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MedLinkPortal.Areas.Identity.Pages.Account;

namespace MedLinkPortal.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class ChatController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IWebHostEnvironment _environment;
        private readonly IHubContext<MedLinkPortal.Hubs.ChatHub> _hubContext;
        private readonly ICloudinaryService _cloudinaryService;
        private readonly IAdminGovernanceService _governance;

        public ChatController(ApplicationDbContext context, UserManager<ApplicationUser> userManager, IWebHostEnvironment environment, IHubContext<MedLinkPortal.Hubs.ChatHub> hubContext, ICloudinaryService cloudinaryService, IAdminGovernanceService governance)
        {
            _context = context;
            _userManager = userManager;
            _environment = environment;
            _hubContext = hubContext;
            _cloudinaryService = cloudinaryService;
            _governance = governance;
        }

        [HttpGet]
        public async Task<IActionResult> Messages(string? patientId)
        {
            var userId = _userManager.GetUserId(User);
            if (userId == null) return Unauthorized();

            // 1. Get IDs of all users who have messaged this Admin
            var usersWithMessagesIds = await _context.ChatMessages
                .Where(m => m.SenderId == userId || m.ReceiverId == userId)
                .Select(m => m.SenderId == userId ? m.ReceiverId : m.SenderId)
                .Distinct()
                .ToListAsync();

            // 2. Get all patients
            var patients = await _userManager.GetUsersInRoleAsync("Patient");
            var patientIds = patients.Select(p => p.Id).ToList();

            // 3. Combine IDs
            var allContactIds = usersWithMessagesIds.Union(patientIds).Distinct().ToList();

            // 4. Fetch User objects
            var allContacts = await _userManager.Users
                .Where(u => allContactIds.Contains(u.Id))
                .ToListAsync();

            // 5. Enhance contacts with last message timestamp for sorting
            var contactsWithTime = new List<(ApplicationUser User, DateTime LastMessageTime)>();
            foreach (var contact in allContacts)
            {
                var lastMsgTime = await _context.ChatMessages
                    .Where(m => (m.SenderId == userId && m.ReceiverId == contact.Id) ||
                                (m.SenderId == contact.Id && m.ReceiverId == userId))
                    .OrderByDescending(m => m.Timestamp)
                    .Select(m => m.Timestamp)
                    .FirstOrDefaultAsync();
                
                contactsWithTime.Add((contact, lastMsgTime == default ? DateTime.MinValue : lastMsgTime));
            }

            // Sort by most recent first, then by name
            var sortedContacts = contactsWithTime
                .OrderByDescending(c => c.LastMessageTime)
                .ThenBy(c => c.User.Name ?? c.User.Email)
                .Select(c => c.User)
                .ToList();

            if (!sortedContacts.Any())
            {
                sortedContacts = await _userManager.Users.Take(50).ToListAsync();
            }

            ViewBag.SelectedPatientId = patientId;
            return View(sortedContacts);
        }

        [HttpGet]
        public async Task<IActionResult> GetMessages(string otherUserId)
        {
            var currentUserId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(currentUserId)) return Unauthorized();

            var messages = await _context.ChatMessages
                .Where(m => (m.SenderId == currentUserId && m.ReceiverId == otherUserId) ||
                            (m.SenderId == otherUserId && m.ReceiverId == currentUserId))
                .OrderBy(m => m.Timestamp)
                .Select(m => new {
                    m.Id,
                    m.Content,
                    m.SenderId,
                    m.Timestamp,
                    AttachmentPath = m.AttachmentUrl,
                    m.AttachmentType,
                    m.MessageType,
                    m.IsRead,
                    IsMe = m.SenderId == currentUserId
                })
                .ToListAsync();

            return Json(messages);
        }

        [HttpPost]
        public async Task<IActionResult> SendMessage(string receiverId, string content, IFormFile? attachment)
        {
            var senderId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(senderId)) return Unauthorized();

            var now = DateTime.UtcNow;

            var message = new ChatMessage
            {
                SenderId = senderId,
                ReceiverId = receiverId,
                Content = content ?? "",
                Timestamp = now,
                MessageType = "Text"
            };

            if (attachment != null && attachment.Length > 0)
            {
                var attachUrl = attachment.ContentType.StartsWith("image/")
                    ? await _cloudinaryService.UploadImageAsync(attachment, "admin_chat")
                    : await _cloudinaryService.UploadRawFileAsync(attachment, "admin_chat");

                if (!string.IsNullOrEmpty(attachUrl))
                {
                    message.AttachmentUrl = attachUrl;
                    message.AttachmentType = attachment.ContentType.StartsWith("image/") ? "image" : "file";
                    message.AttachmentName = attachment.FileName;
                    message.MessageType = "Document";
                    if (string.IsNullOrEmpty(message.Content))
                        message.Content = "[Attachment: " + attachment.FileName + "]";
                }
            }

            _context.ChatMessages.Add(message);
            await _context.SaveChangesAsync();
            
            var senderName = "Admin";
            var type = message.AttachmentType?.ToLower() ?? "text";
            
            await _hubContext.Clients.User(receiverId).SendAsync("ReceiveMessage", senderName, message.Content, type, message.AttachmentUrl, message.AttachmentName, senderId);
            await _hubContext.Clients.User(senderId).SendAsync("ReceiveMessage", senderName, message.Content, type, message.AttachmentUrl, message.AttachmentName, senderId);

            return Json(new { success = true, messageId = message.Id });
        }

        [HttpGet]
        public async Task<IActionResult> Violations()
        {
            var logs = await _context.MessageViolationLogs
                .OrderByDescending(v => v.CreatedAt)
                .Take(200)
                .ToListAsync();

            var userIds = logs.Select(l => l.SenderId)
                .Concat(logs.Where(l => !string.IsNullOrEmpty(l.ReceiverId)).Select(l => l.ReceiverId!))
                .Distinct()
                .ToList();

            var users = await _context.Users
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id);

            ViewBag.UsersMap = users;
            return View(logs);
        }

        [HttpPost]
        public async Task<IActionResult> ToggleChatMute(string userId, bool mute, string? reason)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null) return Json(new { success = false, message = "User not found." });

            user.IsChatMuted = mute;
            user.ChatMuteReason = mute ? (string.IsNullOrWhiteSpace(reason) ? "Restricted due to contact-sharing policy violation" : reason.Trim()) : null;
            await _userManager.UpdateAsync(user);

            await _governance.LogAuditAsync(_userManager.GetUserId(User) ?? "", User.Identity?.Name ?? "Admin",
                mute ? "MuteUserChat" : "UnmuteUserChat", "User", userId,
                $"Chat {(mute ? "muted" : "unmuted")} for {user.Email}. Reason: {user.ChatMuteReason ?? "N/A"}",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            return Json(new { success = true, message = mute ? "User chat muted." : "User chat unmuted." });
        }

        [HttpGet]
        public async Task<IActionResult> Audit(string? userA, string? userB)
        {
            var recentMessages = await _context.ChatMessages
                .OrderByDescending(m => m.Timestamp)
                .Take(500)
                .ToListAsync();

            var pairKeys = recentMessages
                .Where(m => !string.IsNullOrEmpty(m.SenderId) && !string.IsNullOrEmpty(m.ReceiverId))
                .Select(m => string.CompareOrdinal(m.SenderId, m.ReceiverId) <= 0
                    ? (A: m.SenderId, B: m.ReceiverId)
                    : (A: m.ReceiverId, B: m.SenderId))
                .Distinct()
                .Take(50)
                .ToList();

            var allIds = pairKeys.SelectMany(p => new[] { p.A, p.B }).ToList();
            if (!string.IsNullOrEmpty(userA)) allIds.Add(userA);
            if (!string.IsNullOrEmpty(userB)) allIds.Add(userB);
            allIds = allIds.Distinct().ToList();

            var users = await _context.Users
                .Where(u => allIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id);

            List<ChatMessage> conversation = new();
            if (!string.IsNullOrEmpty(userA) && !string.IsNullOrEmpty(userB))
            {
                conversation = await _context.ChatMessages
                    .Where(m => (m.SenderId == userA && m.ReceiverId == userB) ||
                                (m.SenderId == userB && m.ReceiverId == userA))
                    .OrderBy(m => m.Timestamp)
                    .ToListAsync();
            }

            ViewBag.Pairs = pairKeys;
            ViewBag.UsersMap = users;
            ViewBag.SelectedA = userA;
            ViewBag.SelectedB = userB;
            return View(conversation);
        }
    }
}
