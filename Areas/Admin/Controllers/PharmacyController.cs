using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using MedLinkPortal.Models;
using MedLinkPortal.Areas.Identity.Pages.Account;
using MedLinkPortal.Services;
using Microsoft.EntityFrameworkCore;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System;
using System.Security.Claims;

namespace MedLinkPortal.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class PharmacyController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IAdminGovernanceService _governance;
        private readonly CompanySurveillanceService _surveillance;
        private readonly PlatformSettingsService _settingsService;

        public PharmacyController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            IAdminGovernanceService governance,
            CompanySurveillanceService surveillance,
            PlatformSettingsService settingsService)
        {
            _context = context;
            _userManager = userManager;
            _governance = governance;
            _surveillance = surveillance;
            _settingsService = settingsService;
        }

        // GET: /Admin/Pharmacy
        public async Task<IActionResult> Index()
        {
            await _surveillance.EnsureSchemaAsync();
            var settings = await _settingsService.GetAsync();
            var pharmacists = await _userManager.GetUsersInRoleAsync("Pharmacist");

            var viewModels = new List<PharmacyAdminViewModel>();

            // Summary stats for ViewBag
            var allOrders = await _context.PharmacyOrders.ToListAsync();
            var payouts = await _context.PartnerPayouts
                .Where(p => p.PartnerType == "Pharmacy")
                .ToListAsync();

            ViewBag.TotalOrders     = allOrders.Count;
            ViewBag.PendingOrders   = allOrders.Count(o => o.Status == PharmacyOrderStatus.Pending || o.Status == PharmacyOrderStatus.Accepted);
            ViewBag.TotalRevenue    = allOrders.Where(o => o.Status == PharmacyOrderStatus.Delivered).Sum(o => o.TotalAmount);
            ViewBag.TotalPharmacies = pharmacists.Count;
            ViewBag.CommissionRate  = settings.PharmacyCommissionPercent;

            foreach (var p in pharmacists)
            {
                var orders = pharmacists.Count == 1
                    ? allOrders.Where(o => o.PharmacistId == p.Id || string.IsNullOrEmpty(o.PharmacistId)).ToList()
                    : allOrders.Where(o => o.PharmacistId == p.Id).ToList();
                var gross = orders.Where(o => o.Status == PharmacyOrderStatus.Delivered).Sum(o => o.TotalAmount);
                var netShare = gross * (1m - (settings.PharmacyCommissionPercent / 100m));
                var paidOut = payouts.Where(x => x.PartnerId == p.Id).Sum(x => x.Amount);

                viewModels.Add(new PharmacyAdminViewModel
                {
                    PharmacistId    = p.Id,
                    PharmacistName  = p.FullName,
                    PharmacistEmail = p.Email ?? "",
                    TotalOrders     = orders.Count,
                    PendingOrders   = orders.Count(o => o.Status == PharmacyOrderStatus.Pending || o.Status == PharmacyOrderStatus.Accepted),
                    DeliveredOrders = orders.Count(o => o.Status == PharmacyOrderStatus.Delivered),
                    TotalRevenue    = gross,
                    NetPayable      = Math.Max(0m, netShare - paidOut),
                    TotalPaidOut    = paidOut,
                    LastOrderDate   = orders.Any() ? orders.Max(o => o.CreatedAt) : (DateTime?)null,
                    IsSuspended     = p.IsSuspended,
                    SuspensionReason = p.SuspensionReason,
                    ApprovalStatus  = p.ApprovalStatus ?? "Approved"
                });
            }

            return View(viewModels);
        }

        // GET: /Admin/Pharmacy/Orders?pharmacistId=xxx
        public async Task<IActionResult> Orders(string? pharmacistId)
        {
            var query = _context.PharmacyOrders
                .Include(o => o.Patient)
                .Include(o => o.OrderItems)
                    .ThenInclude(i => i.Medicine)
                .AsQueryable();

            if (!string.IsNullOrEmpty(pharmacistId))
            {
                var pharmacists = await _userManager.GetUsersInRoleAsync("Pharmacist");
                if (pharmacists.Count <= 1)
                {
                    query = query.Where(o => o.PharmacistId == pharmacistId || string.IsNullOrEmpty(o.PharmacistId));
                }
                else
                {
                    query = query.Where(o => o.PharmacistId == pharmacistId);
                }
                var pharmacist = await _userManager.FindByIdAsync(pharmacistId);
                ViewBag.PharmacistName = pharmacist?.FullName;
            }

            var orders = await query.OrderByDescending(o => o.CreatedAt).ToListAsync();

            // Get all riders for name lookup
            var riderIds = orders.Where(o => o.RiderId.HasValue).Select(o => o.RiderId!.Value).Distinct().ToList();
            var riders = await _context.Riders
                .Include(r => r.User)
                .Where(r => riderIds.Contains(r.Id))
                .ToDictionaryAsync(r => r.Id, r => r.User!.FullName);

            // Get pharmacist names
            var pharmacistIds = orders.Where(o => !string.IsNullOrEmpty(o.PharmacistId))
                                      .Select(o => o.PharmacistId!).Distinct().ToList();
            var pharmacistMap = new Dictionary<string, string>();
            foreach (var pid in pharmacistIds)
            {
                var u = await _userManager.FindByIdAsync(pid);
                if (u != null) pharmacistMap[pid] = u.FullName;
            }

            var viewModels = orders.Select(o => new PharmacyOrderAdminViewModel
            {
                OrderId          = o.Id,
                PatientName      = o.Patient?.FullName ?? "Unknown",
                PatientEmail     = o.Patient?.Email ?? "",
                PharmacistName   = o.PharmacistId != null && pharmacistMap.ContainsKey(o.PharmacistId)
                                       ? pharmacistMap[o.PharmacistId] : "Unassigned",
                MedicinesSummary = o.OrderItems.Any()
                                       ? string.Join(", ", o.OrderItems.Select(i => $"{i.Medicine?.Name ?? "?"} x{i.Quantity}"))
                                       : "—",
                TotalAmount      = o.TotalAmount,
                Status           = o.Status.ToString(),
                StatusCode       = (int)o.Status,
                PaymentMethod    = o.PaymentMethod.ToString(),
                PaymentStatus    = o.PaymentStatus,
                CreatedAt        = o.CreatedAt,
                RiderName        = o.RiderId.HasValue && riders.ContainsKey(o.RiderId.Value)
                                       ? riders[o.RiderId.Value] : null
            }).ToList();

            ViewBag.TotalCount    = viewModels.Count;
            ViewBag.PendingCount  = viewModels.Count(v => v.StatusCode <= 1);
            ViewBag.DeliveredCount = viewModels.Count(v => v.StatusCode == 6);
            ViewBag.TotalRevenue  = viewModels.Where(v => v.StatusCode == 6).Sum(v => v.TotalAmount);

            return View(viewModels);
        }

        // POST: /Admin/Pharmacy/UpdateStatus
        [HttpPost]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> UpdateStatus(int orderId, int status)
        {
            var order = await _context.PharmacyOrders.FindAsync(orderId);
            if (order == null) return NotFound(new { message = "Order not found" });

            order.Status    = (PharmacyOrderStatus)status;
            order.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            return Ok(new { success = true, newStatus = ((PharmacyOrderStatus)status).ToString() });
        }

        [HttpPost]
        public async Task<IActionResult> SuspendPharmacist(string userId, string reason)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null) return NotFound();

            user.IsSuspended = true;
            user.SuspensionReason = string.IsNullOrWhiteSpace(reason) ? "Suspended by Company Admin" : reason.Trim();
            user.SuspendedAt = DateTime.UtcNow;
            await _userManager.UpdateAsync(user);
            await _userManager.UpdateSecurityStampAsync(user);

            await _governance.LogAuditAsync(
                User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin",
                User.Identity?.Name ?? "admin",
                "SuspendPharmacist", "Pharmacist", userId, $"Reason: {user.SuspensionReason}",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            TempData["SuccessMessage"] = $"Pharmacist {user.FullName} suspended.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        public async Task<IActionResult> RestorePharmacist(string userId)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null) return NotFound();

            user.IsSuspended = false;
            user.SuspensionReason = null;
            user.SuspendedAt = null;
            await _userManager.UpdateAsync(user);

            await _governance.LogAuditAsync(
                User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin",
                User.Identity?.Name ?? "admin",
                "RestorePharmacist", "Pharmacist", userId, "Pharmacist account restored",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            TempData["SuccessMessage"] = $"Pharmacist {user.FullName} restored.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        public async Task<IActionResult> ForceLogout(string userId)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user == null) return NotFound();

            await _userManager.UpdateSecurityStampAsync(user);
            await _governance.LogAuditAsync(
                User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin",
                User.Identity?.Name ?? "admin",
                "ForceLogoutPharmacist", "Pharmacist", userId, "Forced session revocation",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            TempData["SuccessMessage"] = $"Sessions revoked for {user.FullName}.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        public async Task<IActionResult> RecordPayout(string partnerId, string partnerName, decimal amount, string? referenceNumber, string? notes)
        {
            await _surveillance.EnsureSchemaAsync();
            if (amount <= 0)
            {
                TempData["ErrorMessage"] = "Payout amount must be greater than zero.";
                return RedirectToAction(nameof(Index));
            }

            _context.PartnerPayouts.Add(new PartnerPayout
            {
                PartnerType = "Pharmacy",
                PartnerId = partnerId,
                PartnerName = partnerName,
                Amount = amount,
                Type = "Payout",
                ReferenceNumber = referenceNumber,
                Notes = notes,
                CreatedByAdminEmail = User.Identity?.Name ?? "admin",
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();

            await _governance.LogAuditAsync(
                User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin",
                User.Identity?.Name ?? "admin",
                "PharmacyPayout", "Pharmacy", partnerId, $"Paid PKR {amount:N0} (Ref: {referenceNumber})",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            TempData["SuccessMessage"] = $"Recorded PKR {amount:N0} payout for {partnerName}.";
            return RedirectToAction(nameof(Index));
        }

        // GET: /Admin/Pharmacy/Inventory
        public async Task<IActionResult> Inventory(string? filter = null)
        {
            var meds = await _context.Medicines.OrderBy(m => m.Name).ToListAsync();
            var now = DateTime.UtcNow;
            ViewBag.TotalMeds = meds.Count;
            ViewBag.ExpiredCount = meds.Count(m => m.ExpiryDate.HasValue && m.ExpiryDate.Value < now);
            ViewBag.LowStockCount = meds.Count(m => (m.StockQuantity ?? 0) <= 10);
            ViewBag.ControlledCount = meds.Count(m => m.PrescriptionRequired == true);
            ViewBag.BlockedCount = meds.Count(m => m.IsActive == false);
            ViewBag.Filter = filter ?? "all";

            if (filter == "expired") meds = meds.Where(m => m.ExpiryDate.HasValue && m.ExpiryDate.Value < now).ToList();
            else if (filter == "lowstock") meds = meds.Where(m => (m.StockQuantity ?? 0) <= 10).ToList();
            else if (filter == "controlled") meds = meds.Where(m => m.PrescriptionRequired == true).ToList();
            else if (filter == "blocked") meds = meds.Where(m => m.IsActive == false).ToList();

            return View(meds);
        }

        [HttpPost]
        public async Task<IActionResult> ToggleMedicineActive(int id)
        {
            var med = await _context.Medicines.FindAsync(id);
            if (med == null) return NotFound();

            med.IsActive = !(med.IsActive ?? true);
            await _context.SaveChangesAsync();

            await _governance.LogAuditAsync(
                User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin",
                User.Identity?.Name ?? "admin",
                med.IsActive == true ? "UnblockMedicine" : "DelistMedicine",
                "Medicine", id.ToString(), $"Medicine: {med.Name}",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            TempData["SuccessMessage"] = $"{med.Name} is now {(med.IsActive == true ? "Active" : "Delisted/Blocked")}.";
            return RedirectToAction(nameof(Inventory));
        }
    }

    // ── ViewModels ─────────────────────────────────────────────────────────────

    public class PharmacyAdminViewModel
    {
        public string PharmacistId    { get; set; } = "";
        public string PharmacistName  { get; set; } = "";
        public string PharmacistEmail { get; set; } = "";
        public int    TotalOrders     { get; set; }
        public int    PendingOrders   { get; set; }
        public int    DeliveredOrders { get; set; }
        public decimal TotalRevenue   { get; set; }
        public decimal NetPayable     { get; set; }
        public decimal TotalPaidOut   { get; set; }
        public DateTime? LastOrderDate { get; set; }
        public bool   IsSuspended     { get; set; }
        public string? SuspensionReason { get; set; }
        public string ApprovalStatus  { get; set; } = "Approved";
    }

    public class PharmacyOrderAdminViewModel
    {
        public int     OrderId          { get; set; }
        public string  PatientName      { get; set; } = "";
        public string  PatientEmail     { get; set; } = "";
        public string  PharmacistName   { get; set; } = "";
        public string  MedicinesSummary { get; set; } = "";
        public decimal TotalAmount      { get; set; }
        public string  Status           { get; set; } = "";
        public int     StatusCode       { get; set; }
        public string  PaymentMethod    { get; set; } = "";
        public string  PaymentStatus    { get; set; } = "";
        public DateTime CreatedAt       { get; set; }
        public string? RiderName        { get; set; }
    }
}
