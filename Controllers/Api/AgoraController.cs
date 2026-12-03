using MedLinkPortal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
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

            var appointment = await _db.Appointments.FindAsync(roomAppointmentId);
            if (appointment == null)
                return NotFound(new { success = false, message = "Appointment not found." });

            var now = DateTime.Now;
            if (appointment.AppointmentDate.Date != now.Date)
                return BadRequest(new { success = false, message = "This appointment's slot is not active today." });

            var status = appointment.Status ?? "";
            if (status.Equals("Completed", StringComparison.OrdinalIgnoreCase) ||
                status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase))
                return BadRequest(new { success = false, message = "This appointment has already been " + status.ToLowerInvariant() + "." });

            // Slot end time check with 15-min grace
            try
            {
                var slotEnd = ParseSlotEnd(appointment.AppointmentDate, appointment.TimeSlot);
                if (now > slotEnd.AddMinutes(15))
                    return BadRequest(new { success = false, message = "The appointment slot time has already passed." });
            }
            catch { /* unparsable slot — don't block */ }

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

                var appointment = await _db.Appointments.FindAsync(req.AppointmentId);
                if (appointment == null)
                    return NotFound(new { success = false, message = "Appointment not found." });

                var now = DateTime.Now;
                if (appointment.AppointmentDate.Date != now.Date)
                    return BadRequest(new { success = false, message = "This appointment's slot is not active today." });

                var status = appointment.Status ?? "";
                if (status.Equals("Completed", StringComparison.OrdinalIgnoreCase) ||
                    status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase))
                    return BadRequest(new { success = false, message = "This appointment has already been " + status.ToLowerInvariant() + "." });

                // Patient must own the appointment; doctors bypass this check (they use their own area endpoints)
                var isDoctor = User.IsInRole("Doctor");
                if (!isDoctor && !string.Equals(appointment.UserId, userId, StringComparison.OrdinalIgnoreCase))
                    return Forbid();

                // Parse slot end time (e.g. "10:00 AM - 10:30 AM") — 15-min grace period
                try
                {
                    var slotEnd = ParseSlotEnd(appointment.AppointmentDate, appointment.TimeSlot);
                    if (now > slotEnd.AddMinutes(15))
                        return BadRequest(new { success = false, message = "The appointment slot time has already passed." });
                }
                catch { /* unparsable slot — don't block */ }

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

        /// <summary>
        /// Returns the slot end time, handling both range ("10:00 AM - 10:30 AM")
        /// and single-time ("10:00 AM") formats. Falls back to AppointmentDate + 30 min.
        /// </summary>
        private static DateTime ParseSlotEnd(DateTime appointmentDate, string? timeSlot)
        {
            var slot = timeSlot ?? "";
            var parts = slot.Split('-');
            if (parts.Length >= 2)
            {
                var endPart = parts.Last().Trim();
                var fmt = endPart.Contains("M", StringComparison.OrdinalIgnoreCase) ? "hh:mm tt" : "HH:mm";
                var parsed = DateTime.ParseExact(endPart, fmt, System.Globalization.CultureInfo.InvariantCulture);
                return appointmentDate.Date.Add(parsed.TimeOfDay);
            }

            var singlePart = slot.Trim();
            if (!string.IsNullOrEmpty(singlePart))
            {
                var fmt = singlePart.ToUpperInvariant().Contains("M") ? "hh:mm tt" : "HH:mm";
                var parsed = DateTime.ParseExact(singlePart, fmt, System.Globalization.CultureInfo.InvariantCulture);
                return appointmentDate.Date.Add(parsed.TimeOfDay).AddMinutes(30);
            }

            // AppointmentDate itself carries the time — use it + 30 min
            return appointmentDate.AddMinutes(30);
        }
    }

    public class AgoraJoinRequest
    {
        public int AppointmentId { get; set; }
        public string? CallType { get; set; } = "video";
    }
}
