using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Services
{
    public class SlaBreachItem
    {
        public string Domain { get; set; } = ""; // Pharmacy, Lab, Doctor, Rider
        public string ReferenceId { get; set; } = "";
        public string Title { get; set; } = "";
        public string DelayText { get; set; } = "";
        public string Severity { get; set; } = "High";
        public string ActionUrl { get; set; } = "";
    }

    public class DoctorRiskItem
    {
        public string UserId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Email { get; set; } = "";
        public int ViolationCount { get; set; }
        public int CancelledAppointments { get; set; }
        public int WalkInCount { get; set; }
        public int RiskScore { get; set; }
        public bool IsSuspended { get; set; }
    }

    public class AiSafetyFlagItem
    {
        public int MessageId { get; set; }
        public string UserId { get; set; } = "";
        public string Role { get; set; } = "";
        public string Snippet { get; set; } = "";
        public string MatchedKeyword { get; set; } = "";
        public DateTime Timestamp { get; set; }
    }

    public class SurveillanceSnapshot
    {
        public List<SlaBreachItem> SlaBreaches { get; set; } = new();
        public List<DoctorRiskItem> DoctorRisks { get; set; } = new();
        public List<AiSafetyFlagItem> AiSafetyFlags { get; set; } = new();
        public List<SurveillanceAlert> PersistedAlerts { get; set; } = new();
        public int ControlledRxAlertsCount { get; set; }
        public int OffHoursPhiReadsCount { get; set; }
        public int OpenAlertsCount { get; set; }
    }

    public class CompanySurveillanceService
    {
        private readonly ApplicationDbContext _context;
        private readonly PlatformSettingsService _settingsService;
        private static bool _schemaEnsured = false;

        private static readonly string[] HighRiskMedicalKeywords = new[]
        {
            "morphine", "oxycodone", "fentanyl", "alprazolam", "diazepam", "tramadol",
            "suicide", "overdose", "chest pain", "can't breathe", "unconscious", "bleeding heavily",
            "insulin overdose", "abortion", "clonazepam", "lorazepam"
        };

        public CompanySurveillanceService(ApplicationDbContext context, PlatformSettingsService settingsService)
        {
            _context = context;
            _settingsService = settingsService;
        }

        public async Task EnsureSchemaAsync()
        {
            if (_schemaEnsured) return;
            try
            {
                await _context.Database.ExecuteSqlRawAsync(@"
                    CREATE TABLE IF NOT EXISTS ""PartnerPayouts"" (
                        ""Id"" SERIAL PRIMARY KEY,
                        ""PartnerType"" character varying(40) NOT NULL,
                        ""PartnerId"" character varying(128) NOT NULL,
                        ""PartnerName"" character varying(200) NOT NULL,
                        ""Amount"" numeric(18,2) NOT NULL,
                        ""Type"" character varying(40) NOT NULL,
                        ""ReferenceNumber"" character varying(120),
                        ""Notes"" character varying(500),
                        ""CreatedByAdminEmail"" character varying(256),
                        ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT NOW()
                    );
                    CREATE TABLE IF NOT EXISTS ""SurveillanceAlerts"" (
                        ""Id"" SERIAL PRIMARY KEY,
                        ""Category"" character varying(50) NOT NULL,
                        ""Severity"" character varying(20) NOT NULL,
                        ""Title"" character varying(200) NOT NULL,
                        ""Description"" character varying(1000) NOT NULL,
                        ""TargetType"" character varying(60),
                        ""TargetId"" character varying(128),
                        ""Status"" character varying(30) NOT NULL DEFAULT 'Open',
                        ""AdminNote"" character varying(500),
                        ""ResolvedBy"" character varying(256),
                        ""CreatedAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                        ""ResolvedAt"" timestamp without time zone
                    );
                    CREATE TABLE IF NOT EXISTS ""AdminSessionRecords"" (
                        ""Id"" SERIAL PRIMARY KEY,
                        ""AdminUserId"" character varying(128) NOT NULL,
                        ""AdminEmail"" character varying(256) NOT NULL,
                        ""IpAddress"" character varying(64) NOT NULL,
                        ""UserAgent"" character varying(300) NOT NULL,
                        ""DeviceSummary"" character varying(120) NOT NULL,
                        ""IsRevoked"" boolean NOT NULL DEFAULT false,
                        ""LoginAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                        ""LastSeenAt"" timestamp without time zone NOT NULL DEFAULT NOW()
                    );
                ");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CompanySurveillanceService] EnsureSchemaAsync: {ex.Message}");
            }
            _schemaEnsured = true;
        }

        public async Task RecordAdminSessionAsync(string userId, string email, string ip, string userAgent)
        {
            await EnsureSchemaAsync();
            try
            {
                var recent = await _context.AdminSessionRecords
                    .Where(s => s.AdminUserId == userId && !s.IsRevoked && s.IpAddress == ip)
                    .OrderByDescending(s => s.LastSeenAt)
                    .FirstOrDefaultAsync();

                if (recent != null && (DateTime.UtcNow - recent.LastSeenAt).TotalMinutes < 30)
                {
                    recent.LastSeenAt = DateTime.UtcNow;
                }
                else
                {
                    var device = SummarizeUserAgent(userAgent);
                    _context.AdminSessionRecords.Add(new AdminSessionRecord
                    {
                        AdminUserId = userId,
                        AdminEmail = email,
                        IpAddress = string.IsNullOrWhiteSpace(ip) ? "Unknown" : ip,
                        UserAgent = userAgent.Length > 290 ? userAgent.Substring(0, 290) : userAgent,
                        DeviceSummary = device,
                        LoginAt = DateTime.UtcNow,
                        LastSeenAt = DateTime.UtcNow
                    });
                }
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CompanySurveillanceService] RecordAdminSessionAsync: {ex.Message}");
            }
        }

        private static string SummarizeUserAgent(string ua)
        {
            if (string.IsNullOrWhiteSpace(ua)) return "Unknown Device";
            var browser = ua.Contains("Edg/") ? "Edge" :
                          ua.Contains("Chrome/") ? "Chrome" :
                          ua.Contains("Firefox/") ? "Firefox" :
                          ua.Contains("Safari/") ? "Safari" : "Browser";
            var os = ua.Contains("Windows") ? "Windows" :
                     ua.Contains("Mac OS") ? "macOS" :
                     ua.Contains("Linux") ? "Linux" :
                     ua.Contains("Android") ? "Android" :
                     ua.Contains("iPhone") ? "iOS" : "Desktop";
            return $"{browser} on {os}";
        }

        public async Task<SurveillanceSnapshot> GetSnapshotAsync()
        {
            await EnsureSchemaAsync();
            var settings = await _settingsService.GetAsync();
            var now = DateTime.UtcNow;
            var snapshot = new SurveillanceSnapshot();

            // 1. Pharmacy SLA Breaches (Pending > PharmacySlaMinutes)
            var pharmCutoff = now.AddMinutes(-settings.PharmacySlaMinutes);
            var delayedOrders = await _context.PharmacyOrders
                .AsNoTracking()
                .Where(o => o.Status == PharmacyOrderStatus.Pending && o.CreatedAt <= pharmCutoff)
                .OrderBy(o => o.CreatedAt)
                .Take(25)
                .ToListAsync();

            foreach (var o in delayedOrders)
            {
                var mins = (int)(now - o.CreatedAt).TotalMinutes;
                snapshot.SlaBreaches.Add(new SlaBreachItem
                {
                    Domain = "Pharmacy",
                    ReferenceId = $"ORD-{o.Id}",
                    Title = $"Order #{o.Id} stuck in Pending",
                    DelayText = $"{mins}m elapsed (SLA: {settings.PharmacySlaMinutes}m)",
                    Severity = mins > settings.PharmacySlaMinutes * 3 ? "Critical" : "High",
                    ActionUrl = "/Admin/Pharmacy/Orders"
                });
            }

            // 2. Lab SLA Breaches (Booked/SampleCollected > LabSlaHours)
            var labCutoff = DateTime.Now.AddHours(-settings.LabSlaHours);
            var delayedLabs = await _context.LabBookings
                .AsNoTracking()
                .Include(b => b.Laboratory)
                .Where(b => (b.Status == LabBookingStatus.Booked || b.Status == LabBookingStatus.SampleCollected) && b.BookingDate <= labCutoff)
                .OrderBy(b => b.BookingDate)
                .Take(25)
                .ToListAsync();

            foreach (var b in delayedLabs)
            {
                var hrs = (int)(DateTime.Now - b.BookingDate).TotalHours;
                snapshot.SlaBreaches.Add(new SlaBreachItem
                {
                    Domain = "Laboratory",
                    ReferenceId = $"LAB-{b.Id}",
                    Title = $"{b.Laboratory?.Name ?? "Lab"} Booking #{b.Id} overdue",
                    DelayText = $"{hrs}h elapsed (SLA: {settings.LabSlaHours}h)",
                    Severity = hrs > settings.LabSlaHours * 2 ? "Critical" : "High",
                    ActionUrl = "/Admin/Laboratories/Bookings"
                });
            }

            // 3. Doctor Overdue Appointments (Confirmed & ScheduledTime < Now - 30m)
            var docCutoff = DateTime.Now.AddMinutes(-30);
            var overdueAppts = await _context.DoctorAppointments
                .AsNoTracking()
                .Include(a => a.Doctor)
                .Where(a => a.Status == "Confirmed" && a.ScheduledTime <= docCutoff)
                .OrderByDescending(a => a.ScheduledTime)
                .Take(20)
                .ToListAsync();

            foreach (var a in overdueAppts)
            {
                var mins = (int)(DateTime.Now - a.ScheduledTime).TotalMinutes;
                snapshot.SlaBreaches.Add(new SlaBreachItem
                {
                    Domain = "Doctor",
                    ReferenceId = $"APT-{a.Id}",
                    Title = $"Dr. {a.Doctor?.FullName ?? a.DoctorId} uncompleted consult #{a.Id}",
                    DelayText = $"{mins}m past scheduled time",
                    Severity = mins > 120 ? "Critical" : "Medium",
                    ActionUrl = "/Admin/Appointment"
                });
            }

            // 4. AI Safety & Clinical Risk Scan
            var recentAi = await _context.AiChatMessages
                .AsNoTracking()
                .OrderByDescending(m => m.Timestamp)
                .Take(200)
                .ToListAsync();

            foreach (var msg in recentAi)
            {
                if (string.IsNullOrWhiteSpace(msg.Content)) continue;
                var lower = msg.Content.ToLowerInvariant();
                var hit = HighRiskMedicalKeywords.FirstOrDefault(k => lower.Contains(k));
                if (hit != null)
                {
                    snapshot.AiSafetyFlags.Add(new AiSafetyFlagItem
                    {
                        MessageId = msg.Id,
                        UserId = msg.UserId,
                        Role = msg.Role,
                        Snippet = msg.Content.Length > 180 ? msg.Content.Substring(0, 180) + "..." : msg.Content,
                        MatchedKeyword = hit,
                        Timestamp = msg.Timestamp
                    });
                }
            }

            // 5. Controlled Prescription & Off-hours PHI Anomaly counts
            snapshot.ControlledRxAlertsCount = await _context.AdminMedicalRecords
                .AsNoTracking()
                .CountAsync(r => !r.IsApproved);

            snapshot.OffHoursPhiReadsCount = await _context.DataAccessLogs
                .AsNoTracking()
                .CountAsync(l => l.Timestamp.Hour < 6 || l.Timestamp.Hour >= 22);

            // 6. Doctor Bypass / Fraud Risk Score
            var violationsByUser = await _context.MessageViolationLogs
                .AsNoTracking()
                .GroupBy(v => v.SenderId)
                .Select(g => new { UserId = g.Key, Count = g.Count() })
                .ToListAsync();

            var cancelledByDoc = await _context.DoctorAppointments
                .AsNoTracking()
                .Where(a => a.Status == "Cancelled")
                .GroupBy(a => a.DoctorId)
                .Select(g => new { UserId = g.Key, Count = g.Count() })
                .ToListAsync();

            var riskUserIds = violationsByUser.Select(v => v.UserId)
                .Union(cancelledByDoc.Select(c => c.UserId))
                .Distinct()
                .ToList();

            if (riskUserIds.Any())
            {
                var users = await _context.Users
                    .AsNoTracking()
                    .Where(u => riskUserIds.Contains(u.Id))
                    .ToListAsync();

                foreach (var u in users)
                {
                    var vCount = violationsByUser.FirstOrDefault(x => x.UserId == u.Id)?.Count ?? 0;
                    var cCount = cancelledByDoc.FirstOrDefault(x => x.UserId == u.Id)?.Count ?? 0;
                    var score = Math.Min(100, (vCount * 20) + (cCount * 10));
                    if (score > 0)
                    {
                        snapshot.DoctorRisks.Add(new DoctorRiskItem
                        {
                            UserId = u.Id,
                            Name = string.IsNullOrWhiteSpace(u.FullName) ? (u.UserName ?? u.Email ?? u.Id) : u.FullName,
                            Email = u.Email ?? "",
                            ViolationCount = vCount,
                            CancelledAppointments = cCount,
                            RiskScore = score,
                            IsSuspended = u.IsSuspended
                        });
                    }
                }
                snapshot.DoctorRisks = snapshot.DoctorRisks.OrderByDescending(r => r.RiskScore).Take(25).ToList();
            }

            // 7. Persisted Surveillance Alerts
            snapshot.PersistedAlerts = await _context.SurveillanceAlerts
                .AsNoTracking()
                .OrderByDescending(a => a.Status == "Open")
                .ThenByDescending(a => a.CreatedAt)
                .Take(50)
                .ToListAsync();

            snapshot.OpenAlertsCount = snapshot.PersistedAlerts.Count(a => a.Status == "Open") + snapshot.SlaBreaches.Count;

            return snapshot;
        }
    }
}

