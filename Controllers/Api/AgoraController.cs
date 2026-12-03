using MedLinkPortal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MedLinkPortal.Areas.Identity.Pages.Account;
using MedLinkPortal.Models;
using System.Security.Claims;

namespace MedLinkPortal.Controllers.Api
{
    /// <summary>
    /// Issues short-lived Agora RTC tokens so the client never needs the App Certificate.
    /// GET /api/agora/token?channelName=room_42&uid=0
    /// </summary>
    [ApiController]
    [Route("api/agora")]
    [Authorize(AuthenticationSchemes = "Bearer,Identity.Application")]
    public class AgoraController : ControllerBase
    {
        private readonly AgoraTokenService _agora;
        private readonly IConfiguration _config;
        private readonly ApplicationDbContext _db;

        public AgoraController(AgoraTokenService agora, IConfiguration config, ApplicationDbContext db)
        {
            _agora = agora;
            _config = config;
            _db = db;
        }

        /// <summary>
        /// Returns a short-lived RTC token + App ID for a channel join.
        /// channelName — e.g. "room_42" where 42 is appointmentId
        /// uid          — numeric UID (0 = let Agora assign)
        /// </summary>
        [HttpGet("token")]
        public async Task<IActionResult> GetToken([FromQuery] string channelName, [FromQuery] uint uid = 0)
        {
            if (string.IsNullOrWhiteSpace(channelName))
                return BadRequest(new { success = false, message = "channelName is required." });

            // Only "room_{appointmentId}" channels are allowed, and the appointment must be active
            if (!channelName.StartsWith("room_", StringComparison.OrdinalIgnoreCase))
                return BadRequest(new { success = false, message = "Invalid channel name." });

            if (!int.TryParse(channelName["room_".Length..], out var roomAppointmentId) || roomAppointmentId <= 0)
                return BadRequest(new { success = false, message = "Invalid channel name." });

            var appointment = await _db.Appointments
                .Include(a => a.Doctor)
                .FirstOrDefaultAsync(a => a.Id == roomAppointmentId);
            if (appointment == null)
                return NotFound(new { success = false, message = "Appointment not found." });

            var slotWindow = MedLinkPortal.Helpers.AppointmentTimeHelper.Evaluate(
                appointment.AppointmentDate,
                appointment.TimeSlot,
                appointment.Status,
                appointment.ConsultationType,
                appointment.Doctor?.SlotDuration ?? MedLinkPortal.Helpers.AppointmentTimeHelper.DefaultSlotDurationMinutes);

            if (slotWindow.State == MedLinkPortal.Helpers.AppointmentJoinState.Completed ||
                slotWindow.State == MedLinkPortal.Helpers.AppointmentJoinState.Cancelled)
                return BadRequest(new { success = false, message = "This appointment has already been " + (appointment.Status ?? "closed").ToLowerInvariant() + "." });

            if (slotWindow.State == MedLinkPortal.Helpers.AppointmentJoinState.Expired)
                return BadRequest(new { success = false, message = "The appointment slot time has already expired." });

            if (slotWindow.State == MedLinkPortal.Helpers.AppointmentJoinState.Upcoming)
                return BadRequest(new { success = false, message = "Your consultation room opens 10 minutes before the scheduled time." });

            if (slotWindow.State == MedLinkPortal.Helpers.AppointmentJoinState.Physical)
                return BadRequest(new { success = false, message = "This is an in-person clinic visit." });

            try
            {
                var token = _agora.GenerateRtcToken(channelName, uid);
                var appId = Environment.GetEnvironmentVariable("AGORA_APP_ID")
                         ?? _config["Agora:AppId"]
                         ?? string.Empty;

                return Ok(new
                {
                    success = true,
                    token,
                    appId,
                    channelName,
                    uid,
                    expiresInSeconds = 3600
                });
            }
            catch (InvalidOperationException ex)
            {
                return StatusCode(503, new { success = false, message = ex.Message });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, message = "Token generation failed.", detail = ex.Message });
            }
        }

        /// <summary>
        /// Mobile-friendly token endpoint — uses the authenticated user's ID as UID seed.
        /// POST /api/agora/join { appointmentId: 42, callType: "video" }
        /// </summary>
        [HttpPost("join")]
        public async Task<IActionResult> JoinChannel([FromBody] AgoraJoinRequest req)
        {
            if (req == null || req.AppointmentId <= 0)
                return BadRequest(new { success = false, message = "Invalid request." });

            try
            {
                // ── Validate the appointment slot before issuing a token ──
                var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)
                          ?? User.FindFirstValue("sub")
                          ?? "0";

                var appointment = await _db.Appointments
                    .Include(a => a.Doctor)
                    .FirstOrDefaultAsync(a => a.Id == req.AppointmentId);
                if (appointment == null)
                    return NotFound(new { success = false, message = "Appointment not found." });

                // Patient must own the appointment; doctors bypass this check (they use their own area endpoints)
                var isDoctor = User.IsInRole("Doctor");
                if (!isDoctor && !string.Equals(appointment.UserId, userId, StringComparison.OrdinalIgnoreCase))
                    return Forbid();

                var slotWindow = MedLinkPortal.Helpers.AppointmentTimeHelper.Evaluate(
                    appointment.AppointmentDate,
                    appointment.TimeSlot,
                    appointment.Status,
                    appointment.ConsultationType,
                    appointment.Doctor?.SlotDuration ?? MedLinkPortal.Helpers.AppointmentTimeHelper.DefaultSlotDurationMinutes);

                if (slotWindow.State == MedLinkPortal.Helpers.AppointmentJoinState.Completed ||
                    slotWindow.State == MedLinkPortal.Helpers.AppointmentJoinState.Cancelled)
                    return BadRequest(new { success = false, message = "This appointment has already been " + (appointment.Status ?? "closed").ToLowerInvariant() + "." });

                if (slotWindow.State == MedLinkPortal.Helpers.AppointmentJoinState.Expired)
                    return BadRequest(new { success = false, message = "The appointment slot time has already expired." });

                if (slotWindow.State == MedLinkPortal.Helpers.AppointmentJoinState.Upcoming)
                    return BadRequest(new { success = false, message = "Your consultation room opens 10 minutes before the scheduled time." });

                if (slotWindow.State == MedLinkPortal.Helpers.AppointmentJoinState.Physical)
                    return BadRequest(new { success = false, message = "This is an in-person clinic visit." });

                var channelName = $"room_{req.AppointmentId}";
                // Derive a stable numeric UID from the user's claim hash (keeps it consistent per user)
                var uid = (uint)(Math.Abs(userId.GetHashCode()) % 100000 + 1);

                var token = _agora.GenerateRtcToken(channelName, uid);
                var appId = Environment.GetEnvironmentVariable("AGORA_APP_ID")
                         ?? _config["Agora:AppId"]
                         ?? string.Empty;

                return Ok(new
                {
                    success = true,
                    token,
                    appId,
                    channelName,
                    uid,
                    callType = req.CallType ?? "video",
                    expiresInSeconds = 3600
                });
            }
            catch (InvalidOperationException ex)
            {
                return StatusCode(503, new { success = false, message = ex.Message });
            }
        }

    }

    public class AgoraJoinRequest
    {
        public int AppointmentId { get; set; }
        public string? CallType { get; set; } = "video";
    }
}
