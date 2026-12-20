using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using MedLinkPortal.Areas.Identity.Pages.Account;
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
    public class SettingsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly PlatformSettingsService _settingsService;
        private readonly CompanySurveillanceService _surveillance;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IAdminGovernanceService _governance;

        public SettingsController(
            ApplicationDbContext context,
            PlatformSettingsService settingsService,
            CompanySurveillanceService surveillance,
            UserManager<ApplicationUser> userManager,
            IAdminGovernanceService governance)
        {
            _context = context;
            _settingsService = settingsService;
            _surveillance = surveillance;
            _userManager = userManager;
            _governance = governance;
        }

        public async Task<IActionResult> Index()
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            var email = User.Identity?.Name ?? "admin";
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "Unknown";
            var ua = Request.Headers["User-Agent"].ToString();

            await _surveillance.RecordAdminSessionAsync(userId, email, ip, ua);

            var admin = await _context.AdminProfiles.FirstOrDefaultAsync();
            ViewBag.PlatformSettings = await _settingsService.GetAsync();
            ViewBag.Sessions = await _context.AdminSessionRecords
                .AsNoTracking()
                .OrderByDescending(s => s.LastSeenAt)
                .Take(20)
                .ToListAsync();
            ViewBag.RecentAuditLogs = await _context.AdminAuditLogs
                .AsNoTracking()
                .OrderByDescending(l => l.CreatedAt)
                .Take(15)
                .ToListAsync();

            return View(admin);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateControls(PlatformSettings input)
        {
            var email = User.Identity?.Name ?? "admin";
            await _settingsService.UpdateControlsAsync(input, email);

            await _governance.LogAuditAsync(
                User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin",
                email,
                "UpdatePlatformControls", "PlatformSettings", "1",
                $"Maintenance={input.MaintenanceMode}, AiDoctor={input.AiDoctorEnabled}, Video={input.VideoConsultationsEnabled}, Pharmacy={input.PharmacyCheckoutEnabled}, Lab={input.LabBookingsEnabled}, CodLimit={input.RiderCodLimitPkr}",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            TempData["SuccessMessage"] = "Platform kill switches, feature flags, and SLA thresholds updated.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(string currentPassword, string newPassword)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return NotFound();

            if (string.IsNullOrWhiteSpace(currentPassword) || string.IsNullOrWhiteSpace(newPassword))
            {
                TempData["ErrorMessage"] = "Both current and new passwords are required.";
                return RedirectToAction(nameof(Index));
            }

            var result = await _userManager.ChangePasswordAsync(user, currentPassword, newPassword);
            if (!result.Succeeded)
            {
                TempData["ErrorMessage"] = string.Join(" ", result.Errors.Select(e => e.Description));
                return RedirectToAction(nameof(Index));
            }

            await _governance.LogAuditAsync(
                user.Id, user.Email ?? "admin",
                "RotateAdminPassword", "AdminUser", user.Id, "Admin rotated own password",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            TempData["SuccessMessage"] = "Admin password updated successfully.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        public async Task<IActionResult> RevokeSession(int id)
        {
            var session = await _context.AdminSessionRecords.FindAsync(id);
            if (session == null) return NotFound();

            session.IsRevoked = true;
            await _context.SaveChangesAsync();

            var targetUser = await _userManager.FindByIdAsync(session.AdminUserId);
            if (targetUser != null)
            {
                await _userManager.UpdateSecurityStampAsync(targetUser);
            }

            TempData["SuccessMessage"] = $"Revoked session #{id} ({session.DeviceSummary}).";
            return RedirectToAction(nameof(Index));
        }
    }
}
