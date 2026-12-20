using System;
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
    public class SurveillanceController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly CompanySurveillanceService _surveillance;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IAdminGovernanceService _governance;

        public SurveillanceController(
            ApplicationDbContext context,
            CompanySurveillanceService surveillance,
            UserManager<ApplicationUser> userManager,
            IAdminGovernanceService governance)
        {
            _context = context;
            _surveillance = surveillance;
            _userManager = userManager;
            _governance = governance;
        }

        public async Task<IActionResult> Index()
        {
            var snapshot = await _surveillance.GetSnapshotAsync();
            return View(snapshot);
        }

        [HttpPost]
        public async Task<IActionResult> CreateAlert(string category, string severity, string title, string description, string? targetType, string? targetId)
        {
            await _surveillance.EnsureSchemaAsync();
            _context.SurveillanceAlerts.Add(new SurveillanceAlert
            {
                Category = category,
                Severity = severity,
                Title = title,
                Description = description,
                TargetType = targetType,
                TargetId = targetId,
                Status = "Open",
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = "Surveillance alert logged.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        public async Task<IActionResult> ResolveAlert(int id, string status, string? adminNote)
        {
            var alert = await _context.SurveillanceAlerts.FindAsync(id);
            if (alert == null) return NotFound();

            alert.Status = status == "Dismissed" ? "Dismissed" : "Resolved";
            alert.AdminNote = adminNote;
            alert.ResolvedBy = User.Identity?.Name ?? "admin";
            alert.ResolvedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            await _governance.LogAuditAsync(
                User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin",
                User.Identity?.Name ?? "admin",
                "ResolveSurveillanceAlert", "SurveillanceAlert", id.ToString(), $"Status={alert.Status}; Note={adminNote}",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            TempData["SuccessMessage"] = $"Alert #{id} marked as {alert.Status}.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        public async Task<IActionResult> SuspendRiskUser(string userId, string reason)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null) return NotFound();

            user.IsSuspended = true;
            user.SuspensionReason = string.IsNullOrWhiteSpace(reason) ? "Suspended via Fraud & Risk Surveillance" : reason.Trim();
            user.SuspendedAt = DateTime.UtcNow;
            await _userManager.UpdateAsync(user);
            await _userManager.UpdateSecurityStampAsync(user);

            await _governance.LogAuditAsync(
                User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin",
                User.Identity?.Name ?? "admin",
                "SuspendRiskUser", "User", userId, $"Reason: {user.SuspensionReason}",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            TempData["SuccessMessage"] = $"User {user.FullName} suspended and logged out.";
            return RedirectToAction(nameof(Index));
        }
    }
}

