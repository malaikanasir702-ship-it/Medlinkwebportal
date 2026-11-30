using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MedLinkPortal.Models;
using MedLinkPortal.Services;
using MedLinkPortal.Areas.Identity.Pages.Account;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MedLinkPortal.Controllers.Api
{
    [ApiController]
    [Route("api/triage")]
    [Authorize]
    public class TriageController : ControllerBase
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly INotificationService _notificationService;

        public TriageController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            INotificationService notificationService)
        {
            _context = context;
            _userManager = userManager;
            _notificationService = notificationService;
        }

        /// <summary>
        /// Patient polls this endpoint every 5 seconds to check status of their triage request.
        /// </summary>
        [HttpGet("status/{sessionId}")]
        public async Task<IActionResult> GetStatus(string sessionId)
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            var request = await _context.TriageRequests
                .FirstOrDefaultAsync(t => t.SessionId == sessionId && t.PatientUserId == userId);

            if (request == null)
                return NotFound(new { message = "Triage session not found." });

            Doctor? doctor = null;
            if (request.AssignedDoctorId.HasValue)
                doctor = await _context.Doctors.FindAsync(request.AssignedDoctorId.Value);

            return Ok(new
            {
                status = request.Status.ToString(),
                escalationCount = request.EscalationCount,
                priority = request.Priority,
                specialty = request.Specialty,
                noDoctorAvailable = request.Status == TriageStatus.NoDoctorAvailable,
                doctor = doctor != null ? new
                {
                    id = doctor.Id,
                    userId = doctor.UserId,
                    name = doctor.Name,
                    qualification = doctor.Description ?? "Specialist Consultant",
                    image = doctor.Image ?? $"https://ui-avatars.com/api/?name={Uri.EscapeDataString(doctor.Name)}&background=random"
                } : (object?)null,
                analysis = new
                {
                    priority = request.Priority,
                    specialty = request.Specialty,
                    summary = $"Assessed symptoms: {request.Symptoms}. {request.Priority} priority condition requiring {request.Specialty} assessment.",
                    estimatedWait = request.Status == TriageStatus.NoDoctorAvailable
                        ? "No doctors online — we'll notify you"
                        : request.Status == TriageStatus.DoctorAssigned
                            ? "Connected"
                            : "1–2 mins"
                }
            });
        }

        /// <summary>
        /// Doctor accepts the triage request assigned to them.
        /// Flutter opens ConsultationRoomScreen after receiving success response.
        /// </summary>
        [HttpPost("accept")]
        public async Task<IActionResult> AcceptRequest([FromBody] AcceptTriageDto dto)
        {
            var doctorUserId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(doctorUserId)) return Unauthorized();

            var request = await _context.TriageRequests
                .FirstOrDefaultAsync(t => t.SessionId == dto.SessionId
                    && (t.Status == TriageStatus.Pending || t.Status == TriageStatus.Escalated)
                    && t.AssignedDoctorUserId == doctorUserId);

            if (request == null)
                return NotFound(new { message = "Triage request not found or already assigned to another doctor." });

            request.Status = TriageStatus.DoctorAssigned;
            request.AssignedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            var doctor = await _context.Doctors.FirstOrDefaultAsync(d => d.UserId == doctorUserId);
            var patient = await _userManager.FindByIdAsync(request.PatientUserId);

            // Notify patient via FCM that doctor accepted
            await _notificationService.NotifyUserAsync(
                request.PatientUserId,
                NotificationType.General,
                "✅ Doctor Connected!",
                $"Dr. {doctor?.Name ?? "Your doctor"} has accepted your triage request. Starting consultation now.",
                "check-circle",
                "green",
                new Dictionary<string, string>
                {
                    { "type", "triage_accepted" },
                    { "sessionId", request.SessionId },
                    { "doctorUserId", doctorUserId }
                }
            );

            return Ok(new
            {
                success = true,
                patient = new
                {
                    userId = request.PatientUserId,
                    name = patient?.FullName ?? patient?.Email ?? "Patient",
                    symptoms = request.Symptoms,
                    duration = request.Duration,
                    intensity = request.Intensity,
                    priority = request.Priority,
                    specialty = request.Specialty
                }
            });
        }

        /// <summary>
        /// Doctor marks the triage session as complete.
        /// Creates TriageSession record, credits doctor wallet (60% of PKR 499).
        /// </summary>
        [HttpPost("complete")]
        public async Task<IActionResult> CompleteSession([FromBody] CompleteTriageDto dto)
        {
            var doctorUserId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(doctorUserId)) return Unauthorized();

            var request = await _context.TriageRequests
                .FirstOrDefaultAsync(t => t.SessionId == dto.SessionId
                    && t.AssignedDoctorUserId == doctorUserId
                    && t.Status == TriageStatus.DoctorAssigned);

            if (request == null)
                return NotFound(new { message = "Active triage session not found." });

            var now = DateTime.UtcNow;
            var durationMinutes = request.AssignedAt.HasValue
                ? (int)(now - request.AssignedAt.Value).TotalMinutes
                : 0;

            request.Status = TriageStatus.Completed;
            request.CompletedAt = now;
            request.RevenueAmount = 499m;

            var triageSession = new TriageSession
            {
                TriageRequestId = request.Id,
                DoctorUserId = doctorUserId,
                PatientUserId = request.PatientUserId,
                StartedAt = request.AssignedAt ?? now,
                EndedAt = now,
                DurationMinutes = durationMinutes,
                TotalRevenue = 499m,
                DoctorShare = 299.40m,
                PlatformShare = 199.60m,
                DoctorPaid = false,
                CreatedAt = now
            };

            _context.TriageSessions.Add(triageSession);

            // Credit doctor wallet
            var doctorUser = await _userManager.FindByIdAsync(doctorUserId);
            if (doctorUser != null)
            {
                doctorUser.WalletBalance += 299.40m;
                await _userManager.UpdateAsync(doctorUser);

                _context.WalletTransactions.Add(new WalletTransaction
                {
                    DoctorId = doctorUserId,
                    Amount = 299.40m,
                    TransactionType = "EARNING",
                    Description = $"Triage session revenue – Session #{request.SessionId[..8]}",
                    TransactionDate = now,
                    Status = "Completed",
                    NetAmount = 299.40m,
                    PlatformFee = 199.60m
                });
            }

            await _context.SaveChangesAsync();

            await _notificationService.NotifyUserAsync(
                doctorUserId,
                NotificationType.General,
                "💰 Triage Revenue Credited",
                "PKR 299.40 has been credited to your wallet for completing the triage session.",
                "wallet",
                "green"
            );

            return Ok(new
            {
                success = true,
                doctorEarned = 299.40m,
                sessionId = request.SessionId,
                durationMinutes = durationMinutes
            });
        }

        /// <summary>
        /// Patient registers to be notified when a doctor comes online.
        /// The TriageEscalationService's ProcessNoDoctorAvailableAsync loop handles the actual re-queue.
        /// </summary>
        [HttpPost("notify-when-online")]
        public async Task<IActionResult> NotifyWhenOnline([FromBody] NotifyWhenOnlineDto dto)
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            var request = await _context.TriageRequests
                .FirstOrDefaultAsync(t => t.SessionId == dto.SessionId && t.PatientUserId == userId);

            if (request == null)
                return NotFound(new { message = "Session not found." });

            // Status is already NoDoctorAvailable — escalation service will pick it up automatically
            return Ok(new
            {
                registered = true,
                message = "We will notify you as soon as a doctor comes online."
            });
        }
    }

    public class AcceptTriageDto
    {
        public string SessionId { get; set; } = string.Empty;
    }

    public class CompleteTriageDto
    {
        public string SessionId { get; set; } = string.Empty;
    }

    public class NotifyWhenOnlineDto
    {
        public string SessionId { get; set; } = string.Empty;
    }
}
