using System;
using System.Linq;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using MedLinkPortal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Controllers.Api
{
    [Route("api/support")]
    [ApiController]
    [Authorize(AuthenticationSchemes = "Bearer,Identity.Application")]
    public class SupportApiController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SupportTicketService _ticketService;

        public SupportApiController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            SupportTicketService ticketService)
        {
            _context = context;
            _userManager = userManager;
            _ticketService = ticketService;
        }

        [HttpGet("tickets")]
        public async Task<IActionResult> GetMyTickets()
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            var tickets = await _context.SupportTickets
                .AsNoTracking()
                .Where(t => t.SubmittedByUserId == userId)
                .OrderByDescending(t => t.CreatedAt)
                .Select(t => new
                {
                    t.Id,
                    t.TicketNumber,
                    t.Category,
                    t.SubCategory,
                    t.Subject,
                    t.Status,
                    t.Priority,
                    t.CreatedAt,
                    t.FirstResponseAt,
                    t.ResolvedAt,
                    t.ClosedAt,
                    t.SatisfactionRating
                })
                .ToListAsync();

            return Ok(tickets);
        }

        [HttpPost("tickets")]
        public async Task<IActionResult> CreateTicket([FromBody] CreateSupportTicketDto dto)
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            if (string.IsNullOrWhiteSpace(dto.Subject) || string.IsNullOrWhiteSpace(dto.Description))
            {
                return BadRequest(new { Message = "Subject and description are required." });
            }

            var role = User.IsInRole("Doctor") ? "Doctor"
                : User.IsInRole("Pharmacist") ? "Pharmacist"
                : User.IsInRole("LabAdmin") ? "LabAdmin"
                : "Patient";

            var ticket = await _ticketService.CreateTicketAsync(
                userId,
                role,
                string.IsNullOrWhiteSpace(dto.Category) ? "Other" : dto.Category,
                dto.SubCategory,
                dto.Subject.Trim(),
                dto.Description.Trim(),
                dto.RelatedEntityType,
                dto.RelatedEntityId,
                dto.AttachmentUrl);

            return Ok(new
            {
                ticket.Id,
                ticket.TicketNumber,
                ticket.Status,
                ticket.Priority,
                ticket.SlaDeadline,
                ticket.CreatedAt
            });
        }

        [HttpGet("tickets/{id:int}")]
        public async Task<IActionResult> GetTicketDetail(int id)
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            var ticket = await _context.SupportTickets
                .AsNoTracking()
                .Include(t => t.Replies.Where(r => !r.IsInternal).OrderBy(r => r.CreatedAt))
                .FirstOrDefaultAsync(t => t.Id == id && t.SubmittedByUserId == userId);

            if (ticket == null) return NotFound();

            return Ok(new
            {
                ticket.Id,
                ticket.TicketNumber,
                ticket.Category,
                ticket.SubCategory,
                ticket.Subject,
                ticket.Description,
                ticket.Status,
                ticket.Priority,
                ticket.CreatedAt,
                ticket.FirstResponseAt,
                ticket.ResolvedAt,
                ticket.ClosedAt,
                ticket.SatisfactionRating,
                ticket.SatisfactionComment,
                Replies = ticket.Replies.Select(r => new
                {
                    r.Id,
                    r.SenderRole,
                    r.Message,
                    r.AttachmentUrl,
                    r.CreatedAt
                })
            });
        }

        [HttpPost("tickets/{id:int}/reply")]
        public async Task<IActionResult> ReplyToTicket(int id, [FromBody] SupportReplyDto dto)
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            var ticket = await _context.SupportTickets.FirstOrDefaultAsync(t => t.Id == id && t.SubmittedByUserId == userId);
            if (ticket == null) return NotFound();
            if (string.IsNullOrWhiteSpace(dto.Message)) return BadRequest(new { Message = "Message is required." });

            var reply = await _ticketService.AddReplyAsync(id, userId, "User", dto.Message.Trim(), false, dto.AttachmentUrl);
            return Ok(new { reply.Id, reply.Message, reply.CreatedAt });
        }

        [HttpPost("tickets/{id:int}/close-rate")]
        public async Task<IActionResult> CloseAndRate(int id, [FromBody] SupportRateDto dto)
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            var ticket = await _context.SupportTickets.FirstOrDefaultAsync(t => t.Id == id && t.SubmittedByUserId == userId);
            if (ticket == null) return NotFound();

            if (ticket.Status != "Closed")
            {
                await _ticketService.UpdateStatusAsync(id, userId, "User", "Closed");
            }
            if (dto.Rating >= 1 && dto.Rating <= 5)
            {
                await _ticketService.SubmitSatisfactionAsync(id, userId, dto.Rating, dto.Comment);
            }

            return Ok(new { Success = true });
        }

        [HttpGet("kb")]
        [AllowAnonymous]
        public async Task<IActionResult> GetPublicKnowledgeBase()
        {
            var articles = await _context.SupportKnowledgeBase
                .AsNoTracking()
                .Where(k => k.IsPublic)
                .OrderByDescending(k => k.Views)
                .Select(k => new { k.Id, k.Category, k.Title, k.Content })
                .ToListAsync();

            return Ok(articles);
        }
    }

    public class CreateSupportTicketDto
    {
        public string Category { get; set; } = "Other";
        public string? SubCategory { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? RelatedEntityType { get; set; }
        public int? RelatedEntityId { get; set; }
        public string? AttachmentUrl { get; set; }
    }

    public class SupportReplyDto
    {
        public string Message { get; set; } = string.Empty;
        public string? AttachmentUrl { get; set; }
    }

    public class SupportRateDto
    {
        public int Rating { get; set; } = 5;
        public string? Comment { get; set; }
    }
}

