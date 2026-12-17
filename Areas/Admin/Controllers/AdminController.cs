using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using MedLinkPortal.Areas.Admin.Models;
using Microsoft.AspNetCore.Identity;
using MedLinkPortal.Areas.Identity.Pages.Account;
using MedLinkPortal.Services;

namespace MedLinkPortal.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class AdminController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IDbContextFactory<ApplicationDbContext> _contextFactory;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly INotificationService _notificationService;
        private readonly PlatformSettingsService _platformSettings;
        private readonly IAdminGovernanceService _governance;

        public AdminController(
            ApplicationDbContext context,
            IDbContextFactory<ApplicationDbContext> contextFactory,
            UserManager<ApplicationUser> userManager,
            INotificationService notificationService,
            PlatformSettingsService platformSettings,
            IAdminGovernanceService governance)
        {
            _context = context;
            _contextFactory = contextFactory;
            _userManager = userManager;
            _notificationService = notificationService;
            _platformSettings = platformSettings;
            _governance = governance;
        }
        public async Task<IActionResult> Index()
        {
            var today = DateTime.Today;
            var sevenDaysAgo = today.AddDays(-6);
            var thirtyDaysAgo = today.AddDays(-29);

            // Parallelizing core counts with ContextFactory for thread safety
            var patientCountTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.Users.AsNoTracking().CountAsync();
            });
            var physicianCountTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.Doctors.AsNoTracking().CountAsync();
            });
            var unitCountTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.Doctors.AsNoTracking().Select(p => p.Specialty).Distinct().CountAsync();
            });
            var criticalCountTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.AdminPatients.AsNoTracking().CountAsync(p => p.Status == "CRITICAL");
            });

            // Optimized Chart Data - Single Query for 7 days
            var appointmentStats7Task = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.Appointments
                    .AsNoTracking()
                    .Where(a => a.AppointmentDate >= sevenDaysAgo)
                    .GroupBy(a => a.AppointmentDate.Date)
                    .Select(g => new { Date = g.Key, Count = g.Count() })
                    .ToListAsync();
            });

            var recordStats7Task = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.HealthRecords
                    .AsNoTracking()
                    .Where(r => r.Date >= sevenDaysAgo)
                    .GroupBy(r => r.Date.Date)
                    .Select(g => new { Date = g.Key, Count = g.Count() })
                    .ToListAsync();
            });

            // Optimized Chart Data - Single Query for 30 days
            var appointmentStats30Task = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.Appointments
                    .AsNoTracking()
                    .Where(a => a.AppointmentDate >= thirtyDaysAgo)
                    .GroupBy(a => a.AppointmentDate.Date)
                    .Select(g => new { Date = g.Key, Count = g.Count() })
                    .ToListAsync();
            });

            var recordStats30Task = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.HealthRecords
                    .AsNoTracking()
                    .Where(r => r.Date >= thirtyDaysAgo)
                    .GroupBy(r => r.Date.Date)
                    .Select(g => new { Date = g.Key, Count = g.Count() })
                    .ToListAsync();
            });

            var triageQueueTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.Appointments
                    .AsNoTracking()
                    .Include(a => a.Doctor)
                    .Where(a => a.AppointmentDate >= today && a.Status != "Cancelled")
                    .OrderBy(a => a.AppointmentDate)
                    .Take(10)
                    .Select(a => new {
                        name = a.PatientName,
                        unit = a.Doctor.Specialty ?? "General",
                        time = a.TimeSlot ?? a.AppointmentDate.ToString("HH:mm"),
                        color = a.Status == "Confirmed" ? "blue" : 
                                a.Status == "Completed" ? "emerald" : 
                                a.Status == "Pending" ? "amber" : "slate"
                    })
                    .ToListAsync();
            });

            var recentDoctorsTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.Doctors
                    .AsNoTracking()
                    .OrderByDescending(p => p.Id)
                    .Take(5)
                    .Select(d => new {
                        ProfileImage = d.Image,
                        Name = d.Name,
                        Specialty = d.Specialty,
                        Email = "doctor@medlink.com", 
                        Office = d.ClinicAddress ?? "Main Clinic"
                    })
                    .ToListAsync();
            });

            await Task.WhenAll(
                patientCountTask, physicianCountTask, unitCountTask, criticalCountTask,
                appointmentStats7Task, recordStats7Task, 
                appointmentStats30Task, recordStats30Task,
                triageQueueTask, recentDoctorsTask
            );

            ViewBag.PatientCount = patientCountTask.Result;
            ViewBag.PhysicianCount = physicianCountTask.Result;
            ViewBag.UnitCount = unitCountTask.Result;
            ViewBag.CriticalCount = criticalCountTask.Result;

            // Process 7-day stats
            var dates7 = Enumerable.Range(0, 7).Select(i => sevenDaysAgo.AddDays(i).Date).ToList();
            var appts7Dict = appointmentStats7Task.Result.ToDictionary(x => x.Date, x => x.Count);
            var records7Dict = recordStats7Task.Result.ToDictionary(x => x.Date, x => x.Count);
            
            ViewBag.ChartLabels = dates7.Select(d => d.ToString("MMM dd")).ToArray();
            ViewBag.ChartAppointments = dates7.Select(d => appts7Dict.ContainsKey(d) ? appts7Dict[d] : 0).ToArray();
            ViewBag.ChartBillings = new int[7];
            ViewBag.ChartPatients = new int[7];
            ViewBag.ChartRecords = dates7.Select(d => records7Dict.ContainsKey(d) ? records7Dict[d] : 0).ToArray();

            // Process 30-day stats
            var dates30 = Enumerable.Range(0, 30).Select(i => thirtyDaysAgo.AddDays(i).Date).ToList();
            var appts30Dict = appointmentStats30Task.Result.ToDictionary(x => x.Date, x => x.Count);
            var records30Dict = recordStats30Task.Result.ToDictionary(x => x.Date, x => x.Count);

            ViewBag.ChartLabels30 = dates30.Select(d => d.ToString("MMM dd")).ToArray();
            ViewBag.ChartAppointments30 = dates30.Select(d => appts30Dict.ContainsKey(d) ? appts30Dict[d] : 0).ToArray();
            ViewBag.ChartBillings30 = new int[30];
            ViewBag.ChartPatients30 = new int[30];
            ViewBag.ChartRecords30 = dates30.Select(d => records30Dict.ContainsKey(d) ? records30Dict[d] : 0).ToArray();

            ViewBag.TriageQueue = triageQueueTask.Result;
            ViewBag.RecentDoctors = recentDoctorsTask.Result;

            return View();
        }
        [Authorize(Roles = "Admin")]
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        [HttpGet("/Admin/Sitemap")]
        [HttpGet("/Admin/Admin/Sitemap")]
        public IActionResult Sitemap()
        {
            return View();
        }
        public IActionResult Profile()
        {
            var profile = _context.AdminProfiles.FirstOrDefault(p => p.Id == 1);
            return View(profile);
        }
        [HttpPost]
        public IActionResult UpdateProfile([FromBody] AdminProfile updatedProfile)
        {
            if (updatedProfile == null) return BadRequest(new { message = "Invalid profile data" });
            // For update, we don't validate Password as it's optional during update
            ModelState.Remove("Password");
            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage);
                return BadRequest(new { message = "Validation failed", errors = errors });
            }
            var profile = _context.AdminProfiles.FirstOrDefault(p => p.Id == updatedProfile.Id);
            if (profile == null) return NotFound();
            profile.Name = updatedProfile.Name;
            profile.Email = updatedProfile.Email;
            profile.Phone = updatedProfile.Phone;
            profile.Office = updatedProfile.Office;
            profile.Bio = updatedProfile.Bio;
            profile.Specialty = updatedProfile.Specialty;
            profile.ProfileImage = updatedProfile.ProfileImage;
            _context.SaveChanges();
            return Ok();
        }
        public IActionResult Create()
        {
            return View();
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([Bind("Name,Specialty,Email,Phone,Office,Bio,Password")] AdminProfile adminProfile)
        {
            if (ModelState.IsValid)
            {
                _context.Add(adminProfile);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }
            return View(adminProfile);
        }
        public async Task<IActionResult> PaymentRequests()
        {
            var allCount = await _context.WalletTransactions.CountAsync();
            var pendingWithdrawCount = await _context.WalletTransactions
                .CountAsync(t => t.TransactionType == "WITHDRAWAL" && (t.Status == "Pending" || t.Status == "pending" || t.Status == "Approved" || t.Status == "Refunded"));
            
            Console.WriteLine($"[DEBUG] Total Transactions: {allCount}");
            Console.WriteLine($"[DEBUG] Pending/Approved/Refunded Withdrawals: {pendingWithdrawCount}");

            var requests = await _context.WalletTransactions
                .Where(t => t.TransactionType == "WITHDRAWAL" && (t.Status == "Pending" || t.Status == "pending" || t.Status == "Approved" || t.Status == "Refunded"))
                .Include(t => t.Doctor)
                .OrderByDescending(t => t.TransactionDate)
                .ToListAsync();

            // Load bank details for each doctor (decrypted via UserManager)
            var doctorBankInfo = new Dictionary<string, (string BankName, string AccountTitle, string IBAN)>();
            foreach (var req in requests)
            {
                if (req.DoctorId != null && !doctorBankInfo.ContainsKey(req.DoctorId))
                {
                    var user = await _userManager.FindByIdAsync(req.DoctorId);
                    if (user != null)
                    {
                        doctorBankInfo[req.DoctorId] = (
                            user.BankName ?? "—",
                            user.BankAccountTitle ?? "—",
                            user.BankAccountNumber ?? "—"
                        );
                    }
                }
            }

            ViewBag.DebugTotalCount = allCount;
            ViewBag.DebugPendingCount = pendingWithdrawCount;
            ViewBag.DoctorBankInfo = doctorBankInfo;

            return View(requests);
        }

        [HttpPost]
        public async Task<IActionResult> ApproveWithdrawal(int id, string? paymentReference = null)
        {
            var strategy = _context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync<IActionResult>(async () => {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var walletTx = await _context.WalletTransactions
                        .Include(t => t.Doctor)
                        .FirstOrDefaultAsync(t => t.Id == id);

                    if (walletTx == null) return NotFound();
                    if (walletTx.Status != "Pending" && walletTx.Status != "pending") 
                        return BadRequest(new { message = "Request already processed." });

                    // Update Transaction Status
                    walletTx.Status = "Approved";
                    walletTx.ProcessedDate = DateTime.Now;
                    walletTx.ProcessedBy = User.Identity?.Name ?? "Admin";

                    // Append payment reference if provided
                    if (!string.IsNullOrWhiteSpace(paymentReference))
                    {
                        walletTx.Description = (walletTx.Description ?? "") + $" | Ref: {paymentReference}";
                    }

                    // Update Doctor's financials — WalletBalance already deducted at withdrawal request time
                    // (DoctorController.RequestWithdrawal deducts balance on request)
                    // We only need to increment TotalWithdrawn here
                    if (walletTx.Doctor != null)
                    {
                        walletTx.Doctor.TotalWithdrawn += walletTx.NetAmount > 0 ? walletTx.NetAmount : walletTx.Amount;
                    }

                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    if (!string.IsNullOrEmpty(walletTx.DoctorId))
                    {
                        var netTransferred = walletTx.NetAmount > 0 ? walletTx.NetAmount : walletTx.Amount;
                        var refNote = string.IsNullOrWhiteSpace(paymentReference) ? "" : $" (Ref: {paymentReference.Trim()})";
                        await _notificationService.CreateAndSendNotificationAsync(
                            walletTx.DoctorId,
                            "Withdrawal Transferred",
                            $"PKR {netTransferred:N0} has been transferred to your bank account{refNote}.",
                            "check-circle",
                            "emerald");
                    }

                    await _governance.LogAuditAsync(
                        _userManager.GetUserId(User) ?? "",
                        User.Identity?.Name ?? "Admin",
                        "ApproveWithdrawal",
                        "WalletTransaction",
                        id.ToString(),
                        $"Approved withdrawal #{id} (Amount: PKR {walletTx.Amount:N0}, Ref: {paymentReference ?? "N/A"})",
                        HttpContext.Connection.RemoteIpAddress?.ToString());

                    return Json(new { success = true, message = "Withdrawal approved and payment recorded successfully." });
                }
                catch (Exception ex)
                {
                    if (transaction != null) await transaction.RollbackAsync();
                    return Json(new { success = false, message = "Error: " + (ex.InnerException?.Message ?? ex.Message) });
                }
            });
        }

        [HttpPost]
        public async Task<IActionResult> RefundWithdrawal(int id, string reason)
        {
            if (string.IsNullOrWhiteSpace(reason))
                return BadRequest(new { success = false, message = "A refund reason is required for audit compliance." });

            var trimmedReason = reason.Trim();
            var strategy = _context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync<IActionResult>(async () =>
            {
                using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    var walletTx = await _context.WalletTransactions
                        .Include(t => t.Doctor)
                        .FirstOrDefaultAsync(t => t.Id == id);

                    if (walletTx == null)
                        return NotFound(new { success = false, message = "Withdrawal request not found." });

                    if (walletTx.TransactionType != "WITHDRAWAL")
                        return BadRequest(new { success = false, message = "Only withdrawal requests can be refunded." });

                    if (walletTx.Status != "Pending" && walletTx.Status != "pending")
                        return BadRequest(new { success = false, message = $"Request cannot be refunded because its status is '{walletTx.Status}'." });

                    var adminName = User.Identity?.Name ?? "Admin";
                    var now = DateTime.Now;

                    // 1. Mark original withdrawal as Refunded (immutable audit trail)
                    walletTx.Status = "Refunded";
                    walletTx.ProcessedDate = now;
                    walletTx.ProcessedBy = adminName;
                    walletTx.Description = (walletTx.Description ?? "Withdrawal Request") + $" | Refunded: {trimmedReason}";

                    // 2. Credit full gross amount (including platform fee) back to doctor's wallet
                    if (walletTx.Doctor != null)
                    {
                        walletTx.Doctor.WalletBalance += walletTx.Amount;
                    }

                    // 3. Record reversal credit entry in WalletTransactions ledger
                    var refundLedgerTx = new WalletTransaction
                    {
                        DoctorId = walletTx.DoctorId,
                        Amount = walletTx.Amount,
                        PlatformFee = 0,
                        NetAmount = walletTx.Amount,
                        TransactionType = "REFUND",
                        Status = "Completed",
                        Description = $"Withdrawal Refund (Req #{walletTx.Id}): {trimmedReason}",
                        TransactionDate = now,
                        ProcessedBy = adminName,
                        ProcessedDate = now
                    };
                    _context.WalletTransactions.Add(refundLedgerTx);

                    await _context.SaveChangesAsync();
                    await transaction.CommitAsync();

                    // 4. Notify doctor in real time + persistent notification
                    if (!string.IsNullOrEmpty(walletTx.DoctorId))
                    {
                        await _notificationService.CreateAndSendNotificationAsync(
                            walletTx.DoctorId,
                            "Withdrawal Refunded to Wallet",
                            $"PKR {walletTx.Amount:N0} has been returned to your wallet. Reason: {trimmedReason}",
                            "rotate-ccw",
                            "amber");
                    }

                    await _governance.LogAuditAsync(
                        _userManager.GetUserId(User) ?? "",
                        User.Identity?.Name ?? "Admin",
                        "RefundWithdrawal",
                        "WalletTransaction",
                        id.ToString(),
                        $"Refunded withdrawal #{id} (Amount: PKR {walletTx.Amount:N0}, Reason: {trimmedReason})",
                        HttpContext.Connection.RemoteIpAddress?.ToString());

                    return Json(new { success = true, message = $"PKR {walletTx.Amount:N0} refunded to doctor's wallet." });
                }
                catch (Exception ex)
                {
                    if (transaction != null) await transaction.RollbackAsync();
                    return Json(new { success = false, message = "Error: " + (ex.InnerException?.Message ?? ex.Message) });
                }
            });
        }

        // ── ENTERPRISE COMPANY REVENUE LEDGER ─────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Revenue(string period = "all", DateTime? from = null, DateTime? to = null, string channel = "all")
        {
            var model = await BuildCompanyRevenueAsync(period, from, to, channel);
            return View(model);
        }

        [HttpGet]
        public async Task<IActionResult> ExportRevenueCsv(string period = "all", DateTime? from = null, DateTime? to = null, string channel = "all")
        {
            var model = await BuildCompanyRevenueAsync(period, from, to, channel);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Date,Channel,Reference,Party,GrossAmountPKR,CommissionRate,CompanyEarningPKR,PartnerPayoutPKR,Status");

            string CsvEsc(string? val) => "\"" + (val ?? "").Replace("\"", "\"\"") + "\"";

            foreach (var item in model.Ledger)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(item.Date.ToString("yyyy-MM-dd HH:mm")),
                    CsvEsc(item.Channel),
                    CsvEsc(item.Reference),
                    CsvEsc(item.Party),
                    item.GrossAmount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    CsvEsc(item.CommissionRate),
                    item.CompanyEarning.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    item.PartnerPayout.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                    CsvEsc(item.Status)));
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
            var fileName = $"MedLink_Company_Revenue_{model.Period}_{DateTime.UtcNow:yyyyMMdd}.csv";
            return File(bytes, "text/csv; charset=utf-8", fileName);
        }

        private async Task<CompanyRevenueViewModel> BuildCompanyRevenueAsync(string period, DateTime? from, DateTime? to, string channel)
        {
            var normalizedPeriod = (period ?? "all").Trim().ToLowerInvariant();
            var normalizedChannel = string.IsNullOrWhiteSpace(channel) ? "all" : channel.Trim().ToLowerInvariant();

            var now = DateTime.UtcNow;
            DateTime? startDate = from?.Date;
            DateTime? endDate = to?.Date.AddDays(1).AddTicks(-1);

            if (!startDate.HasValue && !endDate.HasValue)
            {
                switch (normalizedPeriod)
                {
                    case "weekly":
                        startDate = now.Date.AddDays(-6);
                        endDate = now.Date.AddDays(1).AddTicks(-1);
                        break;
                    case "monthly":
                        startDate = now.Date.AddDays(-29);
                        endDate = now.Date.AddDays(1).AddTicks(-1);
                        break;
                    case "yearly":
                        startDate = new DateTime(now.Year, now.Month, 1).AddMonths(-11);
                        endDate = now.Date.AddDays(1).AddTicks(-1);
                        break;
                    default:
                        normalizedPeriod = "all";
                        break;
                }
            }
            else
            {
                normalizedPeriod = "custom";
            }

            bool InRange(DateTime dt)
            {
                if (startDate.HasValue && dt < startDate.Value) return false;
                if (endDate.HasValue && dt > endDate.Value) return false;
                return true;
            }

            var ledger = new List<RevenueLedgerItem>();
            var settings = await _platformSettings.GetAsync();
            var consultRate = settings.ConsultationCommissionPercent;
            var triageRate = settings.TriageCommissionPercent;
            var labRate = settings.LabCommissionPercent;
            var pharmacyRate = settings.PharmacyCommissionPercent;
            var tourismRate = settings.TourismCommissionPercent;
            var withdrawalRate = settings.WithdrawalFeePercent;

            // 1. Doctor Consultations (WalletTransactions EARNING platform fee) & Withdrawal Fees
            var walletTxs = await _context.WalletTransactions
                .Include(w => w.Doctor)
                .AsNoTracking()
                .ToListAsync();

            foreach (var tx in walletTxs.Where(w => InRange(w.TransactionDate)))
            {
                if (tx.TransactionType == "EARNING")
                {
                    var fee = tx.PlatformFee > 0 ? tx.PlatformFee : Math.Max(0m, tx.Amount - tx.NetAmount);
                    if (fee <= 0 && tx.Amount > 0)
                    {
                        // Fallback if PlatformFee wasn't populated separately
                        fee = Math.Round(tx.Amount * (consultRate / 100m), 2);
                    }
                    if (fee > 0)
                    {
                        var pct = tx.Amount > 0 ? Math.Round((fee / tx.Amount) * 100m, 1) : consultRate;
                        ledger.Add(new RevenueLedgerItem
                        {
                            Date = tx.TransactionDate,
                            Channel = "Doctor Consultation",
                            ChannelKey = "consultation",
                            Reference = tx.AppointmentId.HasValue ? $"APPT-{tx.AppointmentId}" : $"TX-{tx.Id}",
                            Party = tx.Doctor?.FullName ?? tx.Doctor?.Email ?? "Physician",
                            GrossAmount = tx.Amount,
                            CommissionRate = $"{pct}%",
                            CompanyEarning = fee,
                            Status = tx.Status
                        });
                    }
                }
                else if (tx.TransactionType == "WITHDRAWAL" && tx.Status == "Approved" && tx.PlatformFee > 0)
                {
                    var wPct = tx.Amount > 0 ? Math.Round((tx.PlatformFee / tx.Amount) * 100m, 1) : withdrawalRate;
                    ledger.Add(new RevenueLedgerItem
                    {
                        Date = tx.ProcessedDate ?? tx.TransactionDate,
                        Channel = "Withdrawal Fee",
                        ChannelKey = "withdrawal",
                        Reference = $"WDR-{tx.Id}",
                        Party = tx.Doctor?.FullName ?? tx.Doctor?.Email ?? "Physician",
                        GrossAmount = tx.Amount,
                        CommissionRate = $"{wPct:0.##}%",
                        CompanyEarning = tx.PlatformFee,
                        Status = "Completed"
                    });
                }
            }

            // 2. Live Triage Sessions (40% Platform Share)
            var triageSessions = await _context.TriageSessions
                .AsNoTracking()
                .ToListAsync();

            foreach (var ts in triageSessions.Where(s => InRange(s.CreatedAt) && s.PlatformShare > 0))
            {
                var tPct = ts.TotalRevenue > 0 ? Math.Round((ts.PlatformShare / ts.TotalRevenue) * 100m, 1) : triageRate;
                ledger.Add(new RevenueLedgerItem
                {
                    Date = ts.EndedAt ?? ts.CreatedAt,
                    Channel = "Live Triage",
                    ChannelKey = "triage",
                    Reference = $"TRIAGE-{ts.Id}",
                    Party = $"Req #{ts.TriageRequestId}",
                    GrossAmount = ts.TotalRevenue,
                    CommissionRate = $"{tPct:0.##}%",
                    CompanyEarning = ts.PlatformShare,
                    Status = ts.DoctorPaid ? "Settled" : "Completed"
                });
            }

            // 3. Subscriptions (Doctor Subscriptions vs AI / Pro Subscriptions)
            var subs = await _context.DoctorSubscriptions
                .Include(s => s.Plan)
                .Include(s => s.DoctorUser)
                .AsNoTracking()
                .ToListAsync();

            foreach (var sub in subs.Where(s => InRange(s.PurchaseDate) && s.Plan != null && s.Plan.Price > 0))
            {
                var planName = sub.Plan!.Name ?? "Subscription";
                var isAiPlan = planName.Contains("AI", StringComparison.OrdinalIgnoreCase)
                            || planName.Contains("Pro", StringComparison.OrdinalIgnoreCase)
                            || planName.Contains("Premium", StringComparison.OrdinalIgnoreCase)
                            || planName.Contains("Enterprise", StringComparison.OrdinalIgnoreCase);

                ledger.Add(new RevenueLedgerItem
                {
                    Date = sub.PurchaseDate,
                    Channel = isAiPlan ? "AI Subscription" : "Doctor Subscription",
                    ChannelKey = isAiPlan ? "ai_subscription" : "subscription",
                    Reference = $"SUB-{sub.Id} ({planName})",
                    Party = sub.DoctorUser?.FullName ?? sub.DoctorUser?.Email ?? "Subscriber",
                    GrossAmount = sub.Plan.Price,
                    CommissionRate = "100%",
                    CompanyEarning = sub.Plan.Price,
                    Status = sub.IsActive ? "Active" : "Expired"
                });
            }

            // 4. Lab Bookings (Dynamic Company Commission)
            var labBookings = await _context.LabBookings
                .Include(b => b.Laboratory)
                .Include(b => b.BookingItems)
                    .ThenInclude(i => i.MedicalTest)
                .AsNoTracking()
                .ToListAsync();

            foreach (var lb in labBookings.Where(b => InRange(b.BookingDate)))
            {
                var gross = lb.BookingItems?.Sum(i => i.MedicalTest != null ? i.MedicalTest.Price : 0m) ?? 0m;
                if (gross <= 0) continue;
                var commission = Math.Round(gross * (labRate / 100m), 2);

                ledger.Add(new RevenueLedgerItem
                {
                    Date = lb.BookingDate,
                    Channel = "Lab Diagnostics",
                    ChannelKey = "lab",
                    Reference = $"LAB-{lb.Id}",
                    Party = lb.Laboratory?.Name ?? "Diagnostic Lab",
                    GrossAmount = gross,
                    CommissionRate = $"{labRate:0.##}%",
                    CompanyEarning = commission,
                    Status = lb.Status.ToString()
                });
            }

            // 5. Pharmacy Orders (Dynamic Company Commission, excluding Cancelled)
            var pharmacyOrders = await _context.PharmacyOrders
                .Include(o => o.Patient)
                .AsNoTracking()
                .Where(o => o.Status != PharmacyOrderStatus.Cancelled)
                .ToListAsync();

            foreach (var po in pharmacyOrders.Where(o => InRange(o.CreatedAt) && o.TotalAmount > 0))
            {
                var commission = Math.Round(po.TotalAmount * (pharmacyRate / 100m), 2);
                ledger.Add(new RevenueLedgerItem
                {
                    Date = po.CreatedAt,
                    Channel = "Pharmacy Orders",
                    ChannelKey = "pharmacy",
                    Reference = $"PHM-{po.Id}",
                    Party = po.Patient?.FullName ?? po.Patient?.Email ?? "Patient Order",
                    GrossAmount = po.TotalAmount,
                    CommissionRate = $"{pharmacyRate:0.##}%",
                    CompanyEarning = commission,
                    Status = po.Status.ToString()
                });
            }

            // 6. Medical Tourism Packages (Paid packages: TravelScheduled, TreatmentCompleted, TourCompleted)
            var tourismRequests = await _context.MedicalTourismRequests
                .Include(r => r.AssignedPackage)
                    .ThenInclude(p => p!.Hospital)
                .AsNoTracking()
                .Where(r => r.AssignedPackage != null && r.AssignedPackage.TotalPrice > 0)
                .ToListAsync();

            foreach (var tr in tourismRequests.Where(r =>
                InRange(r.UpdatedAt ?? r.CreatedAt) &&
                (r.Status == RequestStatus.TravelScheduled ||
                 r.Status == RequestStatus.TreatmentCompleted ||
                 r.Status == RequestStatus.TourCompleted)))
            {
                var gross = tr.AssignedPackage!.TotalPrice;
                var commission = Math.Round(gross * (tourismRate / 100m), 2);
                var hospName = tr.AssignedPackage.Hospital?.Name ?? tr.PreferredCountry ?? "Medical Tourism";
                ledger.Add(new RevenueLedgerItem
                {
                    Date = tr.UpdatedAt ?? tr.CreatedAt,
                    Channel = "Medical Tourism",
                    ChannelKey = "tourism",
                    Reference = $"MT-{tr.Id}",
                    Party = $"{hospName} ({tr.TreatmentType})",
                    GrossAmount = gross,
                    CommissionRate = $"{tourismRate:0.##}%",
                    CompanyEarning = commission,
                    Status = tr.Status.ToString()
                });
            }

            // Compute channel totals before optional channel filter
            var totalAllChannelRev = ledger.Sum(x => x.CompanyEarning);
            var vm = new CompanyRevenueViewModel
            {
                Period = normalizedPeriod,
                FromDate = from,
                ToDate = to,
                SelectedChannel = normalizedChannel,

                ConsultRatePercent = consultRate,
                TriageRatePercent = triageRate,
                LabRatePercent = labRate,
                PharmacyRatePercent = pharmacyRate,
                TourismRatePercent = tourismRate,
                WithdrawalRatePercent = withdrawalRate,

                ConsultationFeeRevenue = ledger.Where(x => x.ChannelKey == "consultation").Sum(x => x.CompanyEarning),
                ConsultationGrossVolume = ledger.Where(x => x.ChannelKey == "consultation").Sum(x => x.GrossAmount),
                ConsultationCount = ledger.Count(x => x.ChannelKey == "consultation"),

                TriageRevenue = ledger.Where(x => x.ChannelKey == "triage").Sum(x => x.CompanyEarning),
                TriageGrossVolume = ledger.Where(x => x.ChannelKey == "triage").Sum(x => x.GrossAmount),
                TriageCount = ledger.Count(x => x.ChannelKey == "triage"),

                SubscriptionRevenue = ledger.Where(x => x.ChannelKey == "subscription").Sum(x => x.CompanyEarning),
                SubscriptionCount = ledger.Count(x => x.ChannelKey == "subscription"),

                AiSubscriptionRevenue = ledger.Where(x => x.ChannelKey == "ai_subscription").Sum(x => x.CompanyEarning),
                AiSubscriptionCount = ledger.Count(x => x.ChannelKey == "ai_subscription"),

                LabCommissionRevenue = ledger.Where(x => x.ChannelKey == "lab").Sum(x => x.CompanyEarning),
                LabGrossVolume = ledger.Where(x => x.ChannelKey == "lab").Sum(x => x.GrossAmount),
                LabCount = ledger.Count(x => x.ChannelKey == "lab"),

                PharmacyCommissionRevenue = ledger.Where(x => x.ChannelKey == "pharmacy").Sum(x => x.CompanyEarning),
                PharmacyGrossVolume = ledger.Where(x => x.ChannelKey == "pharmacy").Sum(x => x.GrossAmount),
                PharmacyCount = ledger.Count(x => x.ChannelKey == "pharmacy"),

                TourismCommissionRevenue = ledger.Where(x => x.ChannelKey == "tourism").Sum(x => x.CompanyEarning),
                TourismGrossVolume = ledger.Where(x => x.ChannelKey == "tourism").Sum(x => x.GrossAmount),
                TourismCount = ledger.Count(x => x.ChannelKey == "tourism"),

                WithdrawalFeeRevenue = ledger.Where(x => x.ChannelKey == "withdrawal").Sum(x => x.CompanyEarning),
                WithdrawalGrossVolume = ledger.Where(x => x.ChannelKey == "withdrawal").Sum(x => x.GrossAmount),
                WithdrawalCount = ledger.Count(x => x.ChannelKey == "withdrawal"),

                // Pipeline / Pending items (unpaid or awaiting settlement)
                PendingTourismGross = tourismRequests
                    .Where(r => r.Status == RequestStatus.PackagePrepared || r.Status == RequestStatus.PaymentPending)
                    .Sum(r => r.AssignedPackage!.TotalPrice),
                PendingTourismCount = tourismRequests
                    .Count(r => r.Status == RequestStatus.PackagePrepared || r.Status == RequestStatus.PaymentPending),

                PendingWithdrawalGross = walletTxs
                    .Where(w => w.TransactionType == "WITHDRAWAL" && w.Status == "Pending")
                    .Sum(w => w.Amount),
                PendingWithdrawalCount = walletTxs
                    .Count(w => w.TransactionType == "WITHDRAWAL" && w.Status == "Pending"),

                PendingLabGross = labBookings
                    .Where(b => b.Status != LabBookingStatus.Ready)
                    .Sum(b => b.BookingItems?.Sum(i => i.MedicalTest != null ? i.MedicalTest.Price : 0m) ?? 0m),
                PendingLabCount = labBookings.Count(b => b.Status != LabBookingStatus.Ready),

                PendingPharmacyGross = pharmacyOrders
                    .Where(o => o.Status == PharmacyOrderStatus.Pending)
                    .Sum(o => o.TotalAmount),
                PendingPharmacyCount = pharmacyOrders.Count(o => o.Status == PharmacyOrderStatus.Pending)
            };

            // Build Channel Breakdown Table (all 8 channels)
            void AddChannelSummary(string name, string key, string rateLabel)
            {
                var items = ledger.Where(x => x.ChannelKey == key).ToList();
                var rev = items.Sum(x => x.CompanyEarning);
                var gross = items.Sum(x => x.GrossAmount);
                vm.ChannelBreakdown.Add(new ChannelSummaryItem
                {
                    Channel = name,
                    ChannelKey = key,
                    RateLabel = rateLabel,
                    Count = items.Count,
                    GrossVolume = gross,
                    CompanyRevenue = rev,
                    PartnerPayout = Math.Max(0m, gross - rev),
                    SharePercent = totalAllChannelRev > 0 ? Math.Round((rev / totalAllChannelRev) * 100m, 1) : 0m
                });
            }

            AddChannelSummary("Doctor Consultations", "consultation", $"{consultRate:0.##}%");
            AddChannelSummary("Live Triage", "triage", $"{triageRate:0.##}%");
            AddChannelSummary("Doctor Subscriptions", "subscription", "100%");
            AddChannelSummary("AI Subscriptions", "ai_subscription", "100%");
            AddChannelSummary("Lab Diagnostics", "lab", $"{labRate:0.##}%");
            AddChannelSummary("Pharmacy Orders", "pharmacy", $"{pharmacyRate:0.##}%");
            AddChannelSummary("Medical Tourism", "tourism", $"{tourismRate:0.##}%");
            AddChannelSummary("Withdrawal Fees", "withdrawal", $"{withdrawalRate:0.##}%");

            vm.ChannelBreakdown = vm.ChannelBreakdown.OrderByDescending(c => c.CompanyRevenue).ToList();

            var filteredLedger = normalizedChannel == "all"
                ? ledger
                : ledger.Where(x => x.ChannelKey == normalizedChannel).ToList();

            filteredLedger = filteredLedger.OrderByDescending(x => x.Date).ToList();

            vm.Ledger = filteredLedger;
            vm.TotalCompanyRevenue = filteredLedger.Sum(x => x.CompanyEarning);
            vm.TotalGrossVolume = filteredLedger.Sum(x => x.GrossAmount);
            vm.TotalPartnerPayouts = Math.Max(0m, vm.TotalGrossVolume - vm.TotalCompanyRevenue);
            vm.TotalTransactions = filteredLedger.Count;
            vm.EffectiveTakeRatePercent = vm.TotalGrossVolume > 0
                ? Math.Round((vm.TotalCompanyRevenue / vm.TotalGrossVolume) * 100m, 2)
                : 0m;
            vm.AverageEarningPerTx = vm.TotalTransactions > 0
                ? Math.Round(vm.TotalCompanyRevenue / vm.TotalTransactions, 2)
                : 0m;

            vm.TopParties = filteredLedger
                .GroupBy(x => x.Party)
                .Select(g => new TopPartyRevenueItem
                {
                    Party = g.Key,
                    PrimaryChannel = g.GroupBy(x => x.Channel).OrderByDescending(c => c.Count()).First().Key,
                    Transactions = g.Count(),
                    GrossVolume = g.Sum(x => x.GrossAmount),
                    CompanyRevenue = g.Sum(x => x.CompanyEarning)
                })
                .OrderByDescending(x => x.CompanyRevenue)
                .Take(6)
                .ToList();

            // Build Trend Series (by day for weekly/monthly, by month for yearly/all)
            if (normalizedPeriod == "weekly" || normalizedPeriod == "monthly")
            {
                int days = normalizedPeriod == "weekly" ? 7 : 30;
                for (int i = days - 1; i >= 0; i--)
                {
                    var d = now.Date.AddDays(-i);
                    vm.TrendLabels.Add(d.ToString("dd MMM"));
                    vm.TrendValues.Add(filteredLedger.Where(x => x.Date.Date == d).Sum(x => x.CompanyEarning));
                }
            }
            else
            {
                for (int i = 11; i >= 0; i--)
                {
                    var m = new DateTime(now.Year, now.Month, 1).AddMonths(-i);
                    vm.TrendLabels.Add(m.ToString("MMM yy"));
                    vm.TrendValues.Add(filteredLedger.Where(x => x.Date.Year == m.Year && x.Date.Month == m.Month).Sum(x => x.CompanyEarning));
                }
            }

            return vm;
        }

        // ── ENTERPRISE AI INTELLIGENCE ──────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> DataIntelligence()
        {
            var totalDocs = await _context.ClinicalDocuments.CountAsync();
            var pendingJobs = await _context.ExtractionJobs.CountAsync(j => j.Status == "Pending" || j.Status == "Processing");
            var completedJobs = await _context.ExtractionJobs.CountAsync(j => j.Status == "Completed");
            var failedJobs = await _context.ExtractionJobs.CountAsync(j => j.Status == "Failed");

            var classifiedRecords = await _context.ClassifiedRecords
                .Include(r => r.Doctor)
                .OrderByDescending(r => r.ProcessedAt)
                .Take(25)
                .ToListAsync();

            var topTags = await _context.MedicalClassificationTags
                .OrderByDescending(t => t.UsageCount)
                .Take(20)
                .ToListAsync();

            ViewBag.TotalDocs = totalDocs;
            ViewBag.PendingJobs = pendingJobs;
            ViewBag.CompletedJobs = completedJobs;
            ViewBag.FailedJobs = failedJobs;
            ViewBag.TopTags = topTags;
            ViewBag.ClassifiedCount = await _context.ClassifiedRecords.CountAsync();

            return View(classifiedRecords);
        }

        [HttpGet]
        public async Task<IActionResult> KnowledgeGraph([FromServices] MedLinkPortal.Services.IKnowledgeGraphService kgService)
        {
            var graphData = await kgService.GetGraphDataAsync();
            var insights = await kgService.GetInsightsAsync();

            ViewBag.NodeCount = graphData.Nodes.Count;
            ViewBag.LinkCount = graphData.Links.Count;
            ViewBag.Insights = insights;
            ViewBag.GraphJson = System.Text.Json.JsonSerializer.Serialize(graphData);

            return View(graphData);
        }

        [HttpGet]
        public async Task<IActionResult> DataGovernance([FromServices] MedLinkPortal.Services.IDataGovernanceService govService)
        {
            var accessLogs = await govService.GetAccessLogsAsync(50);
            var totalConsents = await _context.ConsentRecords.CountAsync();
            var activeConsents = await _context.ConsentRecords.CountAsync(c => c.IsGranted);
            var totalLogs = await _context.DataAccessLogs.CountAsync();

            ViewBag.TotalConsents = totalConsents;
            ViewBag.ActiveConsents = activeConsents;
            ViewBag.TotalAccessLogs = totalLogs;

            return View(accessLogs);
        }

        // ── Live Presence Dashboard ──────────────────────────────────────────

        [HttpGet]
        public IActionResult LivePresence()
        {
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> GetLivePresenceData()
        {
            var now = DateTime.UtcNow;
            var fifteenMinAgo = now.AddMinutes(-15);
            var todayStart = now.Date;
            var todayEnd = todayStart.AddDays(1);

            // ── Doctors ──────────────────────────────────────────────────────
            var doctors = await _context.Doctors
                .AsNoTracking()
                .Include(d => d.User)
                .Where(d => !d.IsSuspended)
                .ToListAsync();

            var todayAppointments = await _context.Appointments
                .AsNoTracking()
                .Where(a => a.AppointmentDate >= todayStart && a.AppointmentDate < todayEnd)
                .Select(a => new { a.DoctorId, a.UserId, a.Status, a.AppointmentDate })
                .ToListAsync();

            var activeTriageRequests = await _context.TriageRequests
                .AsNoTracking()
                .Where(t => t.Status == TriageStatus.DoctorAssigned || t.Status == TriageStatus.Pending || t.Status == TriageStatus.Escalated)
                .Select(t => new { t.PatientUserId, t.AssignedDoctorUserId, t.Status })
                .ToListAsync();

            var triageDoctorUserIds = activeTriageRequests
                .Where(t => t.Status == TriageStatus.DoctorAssigned && !string.IsNullOrEmpty(t.AssignedDoctorUserId))
                .Select(t => t.AssignedDoctorUserId!)
                .ToHashSet();

            var triagePatientUserIds = activeTriageRequests
                .Select(t => t.PatientUserId)
                .ToHashSet();

            var triageConsultingPatientIds = activeTriageRequests
                .Where(t => t.Status == TriageStatus.DoctorAssigned)
                .Select(t => t.PatientUserId)
                .ToHashSet();

            var doctorData = doctors.Select(d =>
            {
                var isOnlinePortal = d.User != null && !string.IsNullOrEmpty(d.User.ActiveSignalRConnectionId);
                var isOnline = d.Online || isOnlinePortal;
                var isInTriage = !string.IsNullOrEmpty(d.UserId) && triageDoctorUserIds.Contains(d.UserId);
                var inConsultation = d.IsInConsultation || isInTriage;

                string statusLabel;
                string statusClass;
                if (inConsultation)
                {
                    statusLabel = "In Consultation";
                    statusClass = "consultation";
                }
                else if (isOnline)
                {
                    statusLabel = isOnlinePortal ? "Online (Portal)" : "Online (App)";
                    statusClass = "online";
                }
                else
                {
                    statusLabel = "Offline";
                    statusClass = "offline";
                }

                var docAppts = todayAppointments.Where(a => a.DoctorId == d.Id).ToList();

                return new
                {
                    id = d.Id,
                    name = d.Name,
                    specialty = d.Specialty,
                    image = d.Image,
                    status = statusLabel,
                    statusClass,
                    isInConsultation = inConsultation,
                    isOnline,
                    isOnlinePortal,
                    todayAppointments = docAppts.Count,
                    completedToday = docAppts.Count(a => a.Status == "Completed"),
                };
            }).OrderByDescending(d => d.isInConsultation)
              .ThenByDescending(d => d.isOnline)
              .ToList();

            // ── Patients (active sessions + SignalR + active triage) ─────────
            var activeSessions = await _context.UserSessions
                .AsNoTracking()
                .Where(s => !s.IsRevoked && s.LastSeen >= fifteenMinAgo)
                .ToListAsync();

            var signalRPatientIds = await _context.Users
                .AsNoTracking()
                .Where(u => !string.IsNullOrEmpty(u.ActiveSignalRConnectionId))
                .Select(u => u.Id)
                .ToListAsync();

            var activeUserIds = activeSessions.Select(s => s.UserId)
                .Concat(signalRPatientIds)
                .Concat(triagePatientUserIds)
                .Distinct()
                .ToList();

            var doctorUserIds = doctors.Select(d => d.UserId).Where(id => id != null).ToHashSet();
            var adminRoleId = await _context.Roles
                .Where(r => r.Name == "Admin")
                .Select(r => r.Id)
                .FirstOrDefaultAsync();
            var adminUserIds = adminRoleId != null
                ? (await _context.UserRoles
                    .Where(ur => ur.RoleId == adminRoleId)
                    .Select(ur => ur.UserId)
                    .ToListAsync()).ToHashSet()
                : new HashSet<string>();

            var patientUserIds = activeUserIds
                .Where(id => !doctorUserIds.Contains(id) && !adminUserIds.Contains(id))
                .ToList();

            var patientUsers = await _context.Users
                .AsNoTracking()
                .Where(u => patientUserIds.Contains(u.Id))
                .ToListAsync();

            var patientData = patientUsers.Select(u =>
            {
                var session = activeSessions
                    .Where(s => s.UserId == u.Id)
                    .OrderByDescending(s => s.LastSeen)
                    .FirstOrDefault();

                var inApptConsultation = todayAppointments
                    .Any(a => a.UserId == u.Id
                        && a.Status == "Confirmed"
                        && a.AppointmentDate <= now.AddMinutes(30)
                        && a.AppointmentDate >= now.AddMinutes(-60));

                var inConsultation = inApptConsultation || triageConsultingPatientIds.Contains(u.Id);

                var lastSeenMinutes = session != null
                    ? (int)Math.Max(0, (now - session.LastSeen).TotalMinutes)
                    : (!string.IsNullOrEmpty(u.ActiveSignalRConnectionId) || triagePatientUserIds.Contains(u.Id) ? 0 : 999);

                string statusLabel = inConsultation ? "In Consultation" :
                                     lastSeenMinutes <= 2 ? "Active Now" :
                                     lastSeenMinutes <= 15 ? $"Active {lastSeenMinutes}m ago" : "Recently Active";

                return new
                {
                    id = u.Id,
                    name = !string.IsNullOrWhiteSpace(u.FullName) ? u.FullName : (u.Email ?? "Patient"),
                    email = u.Email,
                    image = u.ProfileImage,
                    deviceName = session?.DeviceName ?? (!string.IsNullOrEmpty(u.ActiveSignalRConnectionId) ? "Web Portal" : "Live Triage"),
                    lastSeen = session?.LastSeen,
                    lastSeenMinutes,
                    inConsultation,
                    status = statusLabel,
                    statusClass = inConsultation ? "consultation" :
                                  lastSeenMinutes <= 5 ? "online" : "recent",
                };
            }).OrderByDescending(p => p.inConsultation)
              .ThenBy(p => p.lastSeenMinutes)
              .ToList();

            // ── Summary Stats ──────────────────────────────────────────────
            var stats = new
            {
                totalOnlineDoctors = doctorData.Count(d => d.isOnline),
                inConsultationDoctors = doctorData.Count(d => d.isInConsultation),
                freeDoctors = doctorData.Count(d => d.isOnline && !d.isInConsultation),
                offlineDoctors = doctorData.Count(d => !d.isOnline),
                activePatients = patientData.Count,
                patientsInConsultation = patientData.Count(p => p.inConsultation),
            };

            return Json(new { doctors = doctorData, patients = patientData, stats });
        }

        // ─────────────────────────────────────────────────────────────────────
        // DYNAMIC COMMISSION & SUBSCRIPTION PRICING SETTINGS
        // ─────────────────────────────────────────────────────────────────────
        [HttpGet]
        public async Task<IActionResult> PricingSettings()
        {
            var settings = await _platformSettings.GetAsync();
            var plans = await _context.SubscriptionPlans
                .OrderBy(p => p.Price)
                .ThenBy(p => p.Id)
                .ToListAsync();

            var vm = new PricingSettingsViewModel
            {
                Settings = settings,
                Plans = plans
            };

            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateCommissions(PlatformSettings input)
        {
            if (input == null)
            {
                TempData["ErrorMessage"] = "Invalid commission payload.";
                return RedirectToAction(nameof(PricingSettings));
            }

            await _platformSettings.UpdateAsync(input, User?.Identity?.Name ?? "Admin");
            TempData["SuccessMessage"] = "Platform commission rates updated successfully. All new transactions will use these rates.";
            return RedirectToAction(nameof(PricingSettings));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateSubscriptionPlan(int id, string name, decimal price, int patientLimit, string? description, string? features, bool isActive)
        {
            if (string.IsNullOrWhiteSpace(name) || price < 0)
            {
                TempData["ErrorMessage"] = "Plan name is required and price cannot be negative.";
                return RedirectToAction(nameof(PricingSettings));
            }

            if (id == 0)
            {
                var newPlan = new SubscriptionPlan
                {
                    Name = name.Trim(),
                    Price = price,
                    PatientLimit = patientLimit,
                    Description = description?.Trim(),
                    Features = features?.Trim(),
                    IsActive = isActive,
                    CreatedAt = DateTime.UtcNow
                };
                _context.SubscriptionPlans.Add(newPlan);
                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = $"Subscription plan '{newPlan.Name}' created successfully.";
            }
            else
            {
                var plan = await _context.SubscriptionPlans.FindAsync(id);
                if (plan == null)
                {
                    TempData["ErrorMessage"] = "Subscription plan not found.";
                    return RedirectToAction(nameof(PricingSettings));
                }

                plan.Name = name.Trim();
                plan.Price = price;
                plan.PatientLimit = patientLimit;
                plan.Description = description?.Trim();
                plan.Features = features?.Trim();
                plan.IsActive = isActive;

                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = $"Subscription plan '{plan.Name}' updated successfully.";
            }

            return RedirectToAction(nameof(PricingSettings));
        }

        [HttpGet]
        public async Task<IActionResult> AuditLogs(string? actionFilter = null)
        {
            var query = _context.AdminAuditLogs.AsQueryable();
            if (!string.IsNullOrWhiteSpace(actionFilter))
            {
                query = query.Where(a => a.Action == actionFilter);
            }

            var logs = await query
                .OrderByDescending(a => a.CreatedAt)
                .Take(300)
                .ToListAsync();

            ViewBag.ActionFilter = actionFilter;
            ViewBag.DistinctActions = await _context.AdminAuditLogs
                .Select(a => a.Action)
                .Distinct()
                .OrderBy(a => a)
                .ToListAsync();
            return View(logs);
        }

        [HttpGet]
        public async Task<IActionResult> Announcements()
        {
            var history = await _context.AdminAnnouncements
                .OrderByDescending(a => a.CreatedAt)
                .Take(50)
                .ToListAsync();
            return View(history);
        }

        [HttpPost]
        public async Task<IActionResult> SendAnnouncement(string title, string message, string targetAudience = "All")
        {
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(message))
            {
                TempData["ErrorMessage"] = "Title and message are required.";
                return RedirectToAction(nameof(Announcements));
            }

            var recipients = new List<ApplicationUser>();
            if (targetAudience == "Doctors")
            {
                recipients = (await _userManager.GetUsersInRoleAsync("Doctor")).ToList();
            }
            else if (targetAudience == "Patients")
            {
                recipients = (await _userManager.GetUsersInRoleAsync("Patient")).ToList();
            }
            else
            {
                var docs = await _userManager.GetUsersInRoleAsync("Doctor");
                var pats = await _userManager.GetUsersInRoleAsync("Patient");
                recipients = docs.Concat(pats).GroupBy(u => u.Id).Select(g => g.First()).ToList();
            }

            foreach (var user in recipients)
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    user.Id,
                    title.Trim(),
                    message.Trim(),
                    "megaphone",
                    "blue");
            }

            var adminEmail = User.Identity?.Name ?? "Admin";
            _context.AdminAnnouncements.Add(new AdminAnnouncement
            {
                Title = title.Trim(),
                Message = message.Trim(),
                TargetAudience = targetAudience,
                SentByEmail = adminEmail,
                RecipientCount = recipients.Count,
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync();

            await _governance.LogAuditAsync(
                _userManager.GetUserId(User) ?? "",
                adminEmail,
                "BroadcastAnnouncement",
                "Announcement",
                targetAudience,
                $"Sent '{title.Trim()}' to {recipients.Count} {targetAudience} users",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            TempData["SuccessMessage"] = $"Announcement sent to {recipients.Count} recipients.";
            return RedirectToAction(nameof(Announcements));
        }
    }

    public class PricingSettingsViewModel
    {
        public PlatformSettings Settings { get; set; } = new();
        public List<SubscriptionPlan> Plans { get; set; } = new();
    }
}
