using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MedLinkPortal.Areas.Identity.Pages.Account;
using MedLinkPortal.Models;
using MedLinkPortal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Areas.Lab.Controllers
{
    [Area("Lab")]
    [Authorize(Roles = "LabAdmin")]
    public class DashboardController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ICloudinaryService _cloudinaryService;
        private readonly INotificationService _notificationService;
        private readonly PlatformSettingsService _settingsService;
        private readonly SupportTicketService _ticketService;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly CompanySurveillanceService _surveillance;
        private static bool _labSchemaEnsured = false;

        public DashboardController(
            ApplicationDbContext context,
            ICloudinaryService cloudinaryService,
            INotificationService notificationService,
            PlatformSettingsService settingsService,
            SupportTicketService ticketService,
            UserManager<ApplicationUser> userManager,
            CompanySurveillanceService surveillance)
        {
            _context = context;
            _cloudinaryService = cloudinaryService;
            _notificationService = notificationService;
            _settingsService = settingsService;
            _ticketService = ticketService;
            _userManager = userManager;
            _surveillance = surveillance;
        }

        private async Task EnsureLabSchemaAsync()
        {
            if (_labSchemaEnsured) return;
            try
            {
                await _context.Database.ExecuteSqlRawAsync(@"
                    ALTER TABLE ""Laboratories"" ADD COLUMN IF NOT EXISTS ""MaxDailyHomeCollections"" integer NOT NULL DEFAULT 20;
                    ALTER TABLE ""Laboratories"" ADD COLUMN IF NOT EXISTS ""HomeCollectionSlotMinutes"" integer NOT NULL DEFAULT 30;
                    ALTER TABLE ""MedicalTests"" ADD COLUMN IF NOT EXISTS ""IsPackage"" boolean NOT NULL DEFAULT false;
                    ALTER TABLE ""MedicalTests"" ADD COLUMN IF NOT EXISTS ""PackageTestsSummary"" text;
                    ALTER TABLE ""LabBookings"" ADD COLUMN IF NOT EXISTS ""SampleBarcode"" text;
                    ALTER TABLE ""LabBookings"" ADD COLUMN IF NOT EXISTS ""IsSampleRejected"" boolean NOT NULL DEFAULT false;
                    ALTER TABLE ""LabBookings"" ADD COLUMN IF NOT EXISTS ""RejectionReason"" text;
                    ALTER TABLE ""LabTestResults"" ADD COLUMN IF NOT EXISTS ""IsCritical"" boolean NOT NULL DEFAULT false;
                    ALTER TABLE ""LabTestResults"" ADD COLUMN IF NOT EXISTS ""CriticalNotes"" text;
                    ALTER TABLE ""LabTestResults"" ADD COLUMN IF NOT EXISTS ""VerifiedByPathologist"" text;
                ");
            }
            catch { }
            _labSchemaEnsured = true;
        }

        public async Task<IActionResult> Index()
        {
            await EnsureLabSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Content("No Laboratory found or access denied. Please contact system administrator.");

            var bookings = await _context.LabBookings
                .AsNoTracking()
                .Include(b => b.BookingItems).ThenInclude(bi => bi.MedicalTest)
                .Include(b => b.TestResults)
                .Where(b => b.LaboratoryId == lab.Id)
                .OrderByDescending(b => b.BookingDate)
                .Take(200)
                .ToListAsync();

            var now = DateTime.Now;
            var thisMonthStart = new DateTime(now.Year, now.Month, 1);
            var lastMonthStart = thisMonthStart.AddMonths(-1);
            var thisMonthCount = bookings.Count(b => b.BookingDate >= thisMonthStart);
            var lastMonthCount = bookings.Count(b => b.BookingDate >= lastMonthStart && b.BookingDate < thisMonthStart);
            double growthPct = lastMonthCount == 0
                ? (thisMonthCount > 0 ? 100.0 : 0.0)
                : Math.Round(((double)(thisMonthCount - lastMonthCount) / lastMonthCount) * 100.0, 1);

            ViewBag.TotalBookings = bookings.Count;
            ViewBag.PendingCollections = bookings.Count(b => b.Status == LabBookingStatus.Booked);
            ViewBag.InProcessing = bookings.Count(b => b.Status == LabBookingStatus.Processing || b.Status == LabBookingStatus.SampleCollected);
            ViewBag.Ready = bookings.Count(b => b.Status == LabBookingStatus.Ready);
            ViewBag.GrowthPct = growthPct;

            ViewBag.Revenue = bookings
                .SelectMany(b => b.BookingItems ?? Enumerable.Empty<LabBookingItem>())
                .Sum(bi => bi.MedicalTest?.Price ?? 0m);

            ViewBag.Categories = await _context.MedicalTestCategories.ToListAsync();
            ViewBag.LabName = lab.Name;
            ViewBag.LabId = lab.Id;
            return View(bookings);
        }

        public async Task<IActionResult> Performance()
        {
            await EnsureLabSchemaAsync();
            await _surveillance.EnsureSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Content("No Laboratory found.");

            var settings = await _settingsService.GetAsync();
            var bookings = await _context.LabBookings
                .AsNoTracking()
                .Include(b => b.BookingItems).ThenInclude(bi => bi.MedicalTest)
                .Include(b => b.TestResults)
                .Where(b => b.LaboratoryId == lab.Id)
                .OrderByDescending(b => b.BookingDate)
                .Take(200)
                .ToListAsync();

            var payouts = await _context.PartnerPayouts
                .AsNoTracking()
                .Where(p => p.PartnerType == "Laboratory" && p.PartnerId == lab.Id.ToString())
                .OrderByDescending(p => p.CreatedAt)
                .ToListAsync();

            var grossRevenue = bookings
                .Where(b => b.Status == LabBookingStatus.Ready)
                .SelectMany(b => b.BookingItems ?? Enumerable.Empty<LabBookingItem>())
                .Sum(bi => bi.MedicalTest?.Price ?? 0m);

            var commissionPct = settings.LabCommissionPercent;
            var netShare = grossRevenue * (1m - (commissionPct / 100m));
            var totalPaidOut = payouts.Sum(p => p.Amount);
            var netPayable = Math.Max(0m, netShare - totalPaidOut);

            // TAT & SLA Compliance
            var slaHours = settings.LabSlaHours;
            var completed = bookings.Where(b => b.Status == LabBookingStatus.Ready && b.TestResults != null && b.TestResults.Any()).ToList();
            int onTimeCount = 0;
            double totalTatHours = 0;
            foreach (var b in completed)
            {
                var uploaded = b.TestResults.OrderBy(r => r.UploadedDate).First().UploadedDate;
                var hrs = Math.Max(0.1, (uploaded - b.BookingDate).TotalHours);
                totalTatHours += hrs;
                if (hrs <= slaHours) onTimeCount++;
            }
            var overdueActive = bookings.Count(b => b.Status != LabBookingStatus.Ready && (DateTime.Now - b.BookingDate).TotalHours > slaHours);
            var slaCompliancePct = completed.Count > 0 ? Math.Round((double)onTimeCount / completed.Count * 100.0, 1) : 100.0;
            var avgTatHours = completed.Count > 0 ? Math.Round(totalTatHours / completed.Count, 1) : 0.0;

            // 14-day daily trend
            var startDate = DateTime.Today.AddDays(-13);
            var dailyLabels = new List<string>();
            var dailyBookings = new List<int>();
            var dailyRevenue = new List<decimal>();
            for (int i = 0; i < 14; i++)
            {
                var d = startDate.AddDays(i);
                var dayList = bookings.Where(b => b.BookingDate.Date == d).ToList();
                dailyLabels.Add(d.ToString("MMM dd"));
                dailyBookings.Add(dayList.Count);
                dailyRevenue.Add(dayList.SelectMany(b => b.BookingItems ?? Enumerable.Empty<LabBookingItem>()).Sum(bi => bi.MedicalTest?.Price ?? 0m));
            }

            // Top Demanded Tests
            var topTests = bookings
                .SelectMany(b => b.BookingItems ?? Enumerable.Empty<LabBookingItem>())
                .Where(bi => bi.MedicalTest != null)
                .GroupBy(bi => bi.MedicalTest.Name)
                .Select(g => new TopLabTestStat
                {
                    TestName = g.Key,
                    Count = g.Count(),
                    Revenue = g.Sum(x => x.MedicalTest.Price)
                })
                .OrderByDescending(x => x.Count)
                .Take(6)
                .ToList();

            var vm = new LabPerformanceViewModel
            {
                LabName = lab.Name,
                TotalBookings = bookings.Count,
                CompletedBookings = bookings.Count(b => b.Status == LabBookingStatus.Ready),
                HomeCollectionCount = bookings.Count(b => b.IsHomeCollection),
                WalkInCount = bookings.Count(b => !b.IsHomeCollection),
                RejectedSamplesCount = bookings.Count(b => b.IsSampleRejected),
                CriticalResultsCount = bookings.SelectMany(b => b.TestResults ?? Enumerable.Empty<LabTestResult>()).Count(r => r.IsCritical),
                GrossRevenue = grossRevenue,
                CommissionPercent = commissionPct,
                NetEarnings = netShare,
                TotalPaidOut = totalPaidOut,
                NetPayable = netPayable,
                SlaHours = slaHours,
                SlaCompliancePercent = slaCompliancePct,
                AvgTatHours = avgTatHours,
                OverdueActiveCount = overdueActive,
                DailyLabels = dailyLabels,
                DailyBookings = dailyBookings,
                DailyRevenue = dailyRevenue,
                TopTests = topTests,
                Payouts = payouts
            };

            ViewBag.LabName = lab.Name;
            return View(vm);
        }

        public async Task<IActionResult> Profile()
        {
            await EnsureLabSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Content("No Laboratory found.");

            ViewBag.LabName = lab.Name;
            return View(lab);
        }

        [HttpPost]
        public async Task<IActionResult> UpdateProfile(Laboratory labInfo, IFormFile? logoFile)
        {
            await EnsureLabSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null || lab.Id != labInfo.Id) return Json(new { success = false, message = "Access denied" });

            if (logoFile != null && logoFile.Length > 0)
            {
                var uploadedUrl = await _cloudinaryService.UploadImageAsync(logoFile, "lab_logos");
                if (!string.IsNullOrEmpty(uploadedUrl))
                {
                    lab.LogoUrl = uploadedUrl;
                }
            }

            lab.Address = labInfo.Address;
            lab.PhoneNumber = labInfo.PhoneNumber;
            lab.OpenTime = labInfo.OpenTime;
            lab.CloseTime = labInfo.CloseTime;
            lab.HomeCollectionAvailable = labInfo.HomeCollectionAvailable;
            lab.MaxDailyHomeCollections = Math.Clamp(labInfo.MaxDailyHomeCollections, 1, 500);
            lab.HomeCollectionSlotMinutes = Math.Clamp(labInfo.HomeCollectionSlotMinutes, 10, 180);

            await _context.SaveChangesAsync();
            return Json(new { success = true, logoUrl = lab.LogoUrl });
        }

        public async Task<IActionResult> Bookings(string? status = null, string? mode = null, string? search = null)
        {
            await EnsureLabSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Content("No Laboratory found.");

            var query = _context.LabBookings
                .Include(b => b.BookingItems).ThenInclude(bi => bi.MedicalTest)
                .Include(b => b.TestResults)
                .Where(b => b.LaboratoryId == lab.Id)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<LabBookingStatus>(status, out var parsedStatus))
                query = query.Where(b => b.Status == parsedStatus);

            if (mode == "home") query = query.Where(b => b.IsHomeCollection);
            else if (mode == "walkin") query = query.Where(b => !b.IsHomeCollection);

            var bookings = await query.OrderByDescending(b => b.BookingDate).ToListAsync();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                bookings = bookings.Where(b =>
                    b.Id.ToString().Contains(s) ||
                    (b.PatientName?.ToLowerInvariant().Contains(s) ?? false) ||
                    (b.PhoneNumber?.ToLowerInvariant().Contains(s) ?? false) ||
                    (b.SampleBarcode?.ToLowerInvariant().Contains(s) ?? false)).ToList();
            }

            ViewBag.LabName = lab.Name;
            ViewBag.StatusFilter = status ?? "";
            ViewBag.ModeFilter = mode ?? "";
            ViewBag.SearchQuery = search ?? "";
            return View(bookings);
        }

        [HttpGet]
        public async Task<IActionResult> ExportBookingsCsv(string? status = null, string? mode = null)
        {
            var lab = await GetCurrentLabAsync();
            if (lab == null) return NotFound();

            var query = _context.LabBookings
                .Include(b => b.BookingItems).ThenInclude(bi => bi.MedicalTest)
                .Where(b => b.LaboratoryId == lab.Id)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<LabBookingStatus>(status, out var parsedStatus))
                query = query.Where(b => b.Status == parsedStatus);
            if (mode == "home") query = query.Where(b => b.IsHomeCollection);
            else if (mode == "walkin") query = query.Where(b => !b.IsHomeCollection);

            var bookings = await query.OrderByDescending(b => b.BookingDate).ToListAsync();

            var sb = new StringBuilder();
            sb.AppendLine("BookingId,Barcode,PatientName,Phone,Mode,Status,PreferredDate,BookingDate,Tests,AmountPKR");
            foreach (var b in bookings)
            {
                var tests = string.Join(" | ", b.BookingItems?.Select(i => i.MedicalTest?.Name ?? "") ?? Enumerable.Empty<string>());
                var amount = b.BookingItems?.Sum(i => i.MedicalTest?.Price ?? 0m) ?? 0m;
                var barcode = string.IsNullOrEmpty(b.SampleBarcode) ? $"LB-{b.Id:D5}" : b.SampleBarcode;
                sb.AppendLine($"\"LB-{b.Id:D5}\",\"{barcode}\",\"{b.PatientName?.Replace("\"", "\"\"")}\",\"{b.PhoneNumber}\",\"{(b.IsHomeCollection ? "Home" : "Walk-in")}\",\"{b.Status}\",\"{b.PreferredDate:yyyy-MM-dd HH:mm}\",\"{b.BookingDate:yyyy-MM-dd HH:mm}\",\"{tests.Replace("\"", "\"\"")}\",{amount}");
            }

            return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"LabBookings_{DateTime.Now:yyyyMMdd}.csv");
        }

        public async Task<IActionResult> Tests()
        {
            await EnsureLabSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Content("No Laboratory found.");

            var tests = await _context.MedicalTests
                .Include(t => t.Category)
                .Where(t => t.LaboratoryId == lab.Id)
                .OrderBy(t => t.IsPackage)
                .ThenBy(t => t.Name)
                .ToListAsync();

            ViewBag.Categories = await _context.MedicalTestCategories.ToListAsync();
            ViewBag.LabName = lab.Name;
            return View(tests);
        }

        [HttpPost]
        public async Task<IActionResult> UpdateTest(MedicalTest test, string? newCategoryName)
        {
            await EnsureLabSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Json(new { success = false, message = "Access denied" });

            if (!string.IsNullOrWhiteSpace(newCategoryName))
            {
                var category = await _context.MedicalTestCategories.FirstOrDefaultAsync(c => c.Name == newCategoryName);
                if (category == null)
                {
                    category = new MedicalTestCategory { Name = newCategoryName };
                    _context.MedicalTestCategories.Add(category);
                    await _context.SaveChangesAsync();
                }
                test.CategoryId = category.Id;
            }

            var existingTest = await _context.MedicalTests.FirstOrDefaultAsync(t => t.Id == test.Id && t.LaboratoryId == lab.Id);
            if (existingTest == null) return Json(new { success = false, message = "Test not found or access denied" });

            existingTest.Name = test.Name;
            existingTest.Price = test.Price;
            existingTest.ReportTime = test.ReportTime;
            existingTest.SampleType = test.SampleType;
            existingTest.CategoryId = test.CategoryId;
            existingTest.IsPackage = test.IsPackage;
            existingTest.PackageTestsSummary = test.PackageTestsSummary;

            await _context.SaveChangesAsync();
            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> AddTest(MedicalTest test, string? newCategoryName)
        {
            await EnsureLabSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Json(new { success = false });

            if (!string.IsNullOrWhiteSpace(newCategoryName))
            {
                var category = await _context.MedicalTestCategories.FirstOrDefaultAsync(c => c.Name == newCategoryName);
                if (category == null)
                {
                    category = new MedicalTestCategory { Name = newCategoryName };
                    _context.MedicalTestCategories.Add(category);
                    await _context.SaveChangesAsync();
                }
                test.CategoryId = category.Id;
            }

            test.LaboratoryId = lab.Id;
            _context.MedicalTests.Add(test);
            await _context.SaveChangesAsync();
            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> DeleteTest(int id)
        {
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Json(new { success = false, message = "Access denied" });

            var test = await _context.MedicalTests.FirstOrDefaultAsync(t => t.Id == id && t.LaboratoryId == lab.Id);
            if (test == null) return Json(new { success = false, message = "Test not found" });

            _context.MedicalTests.Remove(test);
            await _context.SaveChangesAsync();
            return Json(new { success = true });
        }

        private async Task<Laboratory?> GetCurrentLabAsync()
        {
            var userName = User.Identity?.Name;
            if (string.IsNullOrEmpty(userName)) return null;
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserName == userName);
            if (user?.LaboratoryId != null)
            {
                return await _context.Laboratories.FirstOrDefaultAsync(l => l.Id == user.LaboratoryId);
            }
            return null;
        }

        [HttpPost]
        public async Task<IActionResult> UpdateStatus(int bookingId, LabBookingStatus status)
        {
            await EnsureLabSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Json(new { success = false, message = "Access Denied" });

            var booking = await _context.LabBookings.FirstOrDefaultAsync(b => b.Id == bookingId && b.LaboratoryId == lab.Id);
            if (booking != null)
            {
                booking.Status = status;
                if (string.IsNullOrEmpty(booking.SampleBarcode))
                {
                    booking.SampleBarcode = $"ML-{lab.Id:D2}-{booking.Id:D6}";
                }
                await _context.SaveChangesAsync();

                if (!string.IsNullOrEmpty(booking.PatientId))
                {
                    await _notificationService.NotifyUserAsync(
                        booking.PatientId,
                        NotificationType.General,
                        $"Lab Booking #LB-{booking.Id:D5} Updated",
                        $"Your diagnostic booking at {lab.Name} is now: {status}.");
                }
                return Json(new { success = true, barcode = booking.SampleBarcode });
            }
            return Json(new { success = false, message = "Booking not found or access denied" });
        }

        [HttpPost]
        public async Task<IActionResult> RejectSample(int bookingId, string reason)
        {
            await EnsureLabSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Json(new { success = false, message = "Access Denied" });

            var booking = await _context.LabBookings.FirstOrDefaultAsync(b => b.Id == bookingId && b.LaboratoryId == lab.Id);
            if (booking == null) return Json(new { success = false, message = "Booking not found" });

            booking.IsSampleRejected = true;
            booking.RejectionReason = string.IsNullOrWhiteSpace(reason) ? "Sample quality insufficient — re-collection required" : reason.Trim();
            booking.Status = LabBookingStatus.Booked;
            await _context.SaveChangesAsync();

            if (!string.IsNullOrEmpty(booking.PatientId))
            {
                await _notificationService.NotifyUserAsync(
                    booking.PatientId,
                    NotificationType.General,
                    $"Sample Re-collection Required (#LB-{booking.Id:D5})",
                    $"{lab.Name} flagged your sample: {booking.RejectionReason}. A fresh collection will be scheduled.");
            }

            return Json(new { success = true });
        }

        [HttpGet]
        public async Task<IActionResult> AvailableRiders()
        {
            var busyRiderIds = await _context.RiderSessions
                .Where(s => s.IsActive)
                .Select(s => s.RiderId)
                .Distinct()
                .ToListAsync();

            var available = await _context.Riders
                .Include(r => r.User)
                .Where(r => r.IsActive && !busyRiderIds.Contains(r.Id))
                .Select(r => new
                {
                    id = r.Id,
                    name = r.User != null ? r.User.FirstName + " " + r.User.LastName : "Rider",
                    vehicleType = r.VehicleType,
                    vehicleNumber = r.VehicleNumber
                })
                .ToListAsync();

            return Json(available);
        }

        [HttpPost]
        public async Task<IActionResult> AssignCollectorRider([FromBody] AssignRiderRequest req)
        {
            await EnsureLabSchemaAsync();
            var lab = await GetCurrentLabAsync();
            if (lab == null) return Json(new { success = false, message = "Access Denied" });

            var booking = await _context.LabBookings
                .FirstOrDefaultAsync(b => b.Id == req.OrderId && b.LaboratoryId == lab.Id);

            if (booking == null) return NotFound(new { message = "Booking not found." });
            if (!booking.IsHomeCollection) return BadRequest(new { message = "Rider assignment only for home collection bookings." });
            if (booking.Status != LabBookingStatus.Booked) return Conflict(new { message = "Booking must be in Booked status to assign a rider." });

            var rider = await _context.Riders.Include(r => r.User).FirstOrDefaultAsync(r => r.Id == req.RiderId);
            if (rider == null) return NotFound(new { message = "Rider not found." });
            if (!rider.IsActive) return BadRequest(new { message = "Rider is deactivated." });

            booking.RiderId = rider.Id;
            booking.Status = LabBookingStatus.RiderAssigned;
            if (string.IsNullOrEmpty(booking.SampleBarcode))
                booking.SampleBarcode = $"ML-{lab.Id:D2}-{booking.Id:D6}";

            var exists = await _context.RiderSessions.AnyAsync(s => s.RiderId == rider.Id && s.OrderId == req.OrderId && s.OrderType == "LabBooking" && s.IsActive);
            if (!exists)
            {
                _context.RiderSessions.Add(new RiderSession
                {
                    RiderId = rider.Id,
                    OrderId = req.OrderId,
                    OrderType = "LabBooking",
                    IsActive = true,
                    LastUpdatedAt = DateTime.UtcNow
                });
            }

            await _context.SaveChangesAsync();

            if (!string.IsNullOrEmpty(booking.PatientId))
            {
                var riderName = rider.User != null ? $"{rider.User.FirstName} {rider.User.LastName}".Trim() : "A collector";
                await _notificationService.NotifyUserAsync(
                    booking.PatientId,
                    NotificationType.General,
                    "Sample Collector Assigned",
                    $"{riderName} has been dispatched by {lab.Name} for your home sample collection.",
                    data: new Dictionary<string, string> { { "orderId", req.OrderId.ToString() }, { "orderType", "LabBooking" } });
            }

            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> UploadReport(int bookingId, IFormFile reportFile, bool isCritical = false, string? criticalNotes = null, string? verifiedByPathologist = null)
        {
            await EnsureLabSchemaAsync();
            if (reportFile == null || reportFile.Length == 0) return Json(new { success = false, message = "File is empty" });

            var lab = await GetCurrentLabAsync();
            if (lab == null) return Json(new { success = false, message = "Access Denied" });

            var booking = await _context.LabBookings.FirstOrDefaultAsync(b => b.Id == bookingId && b.LaboratoryId == lab.Id);
            if (booking == null) return Json(new { success = false, message = "Booking not found or access denied" });

            var reportUrl = await _cloudinaryService.UploadRawFileAsync(reportFile, "lab_reports");
            if (string.IsNullOrEmpty(reportUrl))
                return Json(new { success = false, message = "Failed to upload report" });

            var result = new LabTestResult
            {
                LabBookingId = bookingId,
                ReportUrl = reportUrl,
                UploadedDate = DateTime.Now,
                IsCritical = isCritical,
                CriticalNotes = criticalNotes,
                VerifiedByPathologist = verifiedByPathologist
            };

            _context.LabTestResults.Add(result);
            booking.Status = LabBookingStatus.Ready;
            booking.IsSampleRejected = false;
            await _context.SaveChangesAsync();

            if (!string.IsNullOrEmpty(booking.PatientId))
            {
                var title = isCritical ? $"CRITICAL Lab Result Alert (#LB-{booking.Id:D5})" : $"Lab Report Ready (#LB-{booking.Id:D5})";
                var body = isCritical
                    ? $"URGENT: {lab.Name} uploaded your report with a critical finding ({criticalNotes ?? "Consult your physician immediately"})."
                    : $"Your diagnostic report from {lab.Name} is now ready to download.";
                await _notificationService.NotifyUserAsync(booking.PatientId, NotificationType.General, title, body);
            }

            return Json(new { success = true, reportUrl = result.ReportUrl });
        }

        // ─── Dedicated Lab Area Help & Support ───────────────────────────────
        [HttpGet]
        public async Task<IActionResult> Support()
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
            return View("~/Areas/Lab/Views/Dashboard/Support.cshtml");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SubmitSupportTicket(string category, string subject, string description, IFormFile? attachment = null)
        {
            var userId = _userManager.GetUserId(User)!;
            if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(description))
            {
                TempData["ErrorMessage"] = "Subject and description are required.";
                return RedirectToAction(nameof(Support));
            }

            string? attachmentUrl = null;
            if (attachment != null && attachment.Length > 0)
            {
                attachmentUrl = await _cloudinaryService.UploadRawFileAsync(attachment, "support_attachments");
            }

            var ticket = await _ticketService.CreateTicketAsync(
                userId, "LabAdmin", category ?? "Lab", null, subject.Trim(), description.Trim(), "Laboratory", null, attachmentUrl);

            TempData["SuccessMessage"] = $"Ticket {ticket.TicketNumber} submitted.";
            return RedirectToAction(nameof(SupportTicket), new { id = ticket.Id });
        }

        [HttpGet]
        public async Task<IActionResult> SupportTicket(int id)
        {
            var userId = _userManager.GetUserId(User)!;
            var ticket = await _context.SupportTickets
                .Include(t => t.Replies.Where(r => !r.IsInternal).OrderBy(r => r.CreatedAt))
                    .ThenInclude(r => r.Sender)
                .FirstOrDefaultAsync(t => t.Id == id && t.SubmittedByUserId == userId);

            if (ticket == null)
            {
                TempData["ErrorMessage"] = "Ticket not found.";
                return RedirectToAction(nameof(Support));
            }

            ViewBag.Ticket = ticket;
            return View("~/Areas/Lab/Views/Dashboard/SupportTicket.cshtml");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReplySupportTicket(int ticketId, string message, IFormFile? attachment = null)
        {
            var userId = _userManager.GetUserId(User)!;
            var ticket = await _context.SupportTickets.FirstOrDefaultAsync(t => t.Id == ticketId && t.SubmittedByUserId == userId);
            if (ticket == null) return RedirectToAction(nameof(Support));

            string? attachmentUrl = null;
            if (attachment != null && attachment.Length > 0)
            {
                attachmentUrl = await _cloudinaryService.UploadRawFileAsync(attachment, "support_attachments");
            }

            if (!string.IsNullOrWhiteSpace(message) || !string.IsNullOrEmpty(attachmentUrl))
            {
                var text = string.IsNullOrWhiteSpace(message) ? $"Attachment: {attachment?.FileName}" : message.Trim();
                await _ticketService.AddReplyAsync(ticketId, userId, "User", text, false, attachmentUrl);
            }

            return RedirectToAction(nameof(SupportTicket), new { id = ticketId });
        }
    }

    public class TopLabTestStat
    {
        public string TestName { get; set; } = "";
        public int Count { get; set; }
        public decimal Revenue { get; set; }
    }

    public class LabPerformanceViewModel
    {
        public string LabName { get; set; } = "";
        public int TotalBookings { get; set; }
        public int CompletedBookings { get; set; }
        public int HomeCollectionCount { get; set; }
        public int WalkInCount { get; set; }
        public int RejectedSamplesCount { get; set; }
        public int CriticalResultsCount { get; set; }
        public decimal GrossRevenue { get; set; }
        public decimal CommissionPercent { get; set; }
        public decimal NetEarnings { get; set; }
        public decimal TotalPaidOut { get; set; }
        public decimal NetPayable { get; set; }
        public int SlaHours { get; set; }
        public double SlaCompliancePercent { get; set; }
        public double AvgTatHours { get; set; }
        public int OverdueActiveCount { get; set; }
        public List<string> DailyLabels { get; set; } = new();
        public List<int> DailyBookings { get; set; } = new();
        public List<decimal> DailyRevenue { get; set; } = new();
        public List<TopLabTestStat> TopTests { get; set; } = new();
        public List<PartnerPayout> Payouts { get; set; } = new();
    }
}
