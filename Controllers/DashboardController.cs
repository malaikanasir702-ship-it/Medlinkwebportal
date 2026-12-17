using Microsoft.AspNetCore.Mvc;
using MedLinkPortal.Services;
using MedLinkPortal.Models;
using MedLinkPortal.Areas.Identity.Pages.Account;
using System.Threading.Tasks;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity; // Added for UserManager and SignInManager
using Microsoft.AspNetCore.Identity.UI.Services; // Added for IEmailSender
using System; // Added for DateTime.UtcNow, Guid
using System.IO;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Stripe.Checkout;
using Microsoft.Extensions.Caching.Memory;
using AdminModels = MedLinkPortal.Areas.Admin.Models;

namespace MedLinkPortal.Controllers
{
    [Microsoft.AspNetCore.Authorization.Authorize]
    public class DashboardController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly IAiChatService _aiChatService;
        private readonly IEmailSender _emailSender;
        private readonly Microsoft.AspNetCore.SignalR.IHubContext<MedLinkPortal.Hubs.ChatHub> _hubContext;
        private readonly Services.INotificationService _notificationService;
        private readonly IConfiguration _configuration;
        private readonly ILogger<DashboardController> _logger;
        private readonly INeuralReportService _reportService;
        private readonly IMemoryCache _cache;
        private readonly IDbContextFactory<ApplicationDbContext> _contextFactory;
        private readonly ICloudinaryService _cloudinaryService;
        private readonly Services.PlatformSettingsService _platformSettings;
        private readonly IMessageValidationService _messageValidation;
        private readonly IAdminGovernanceService _governance;

        public DashboardController(ApplicationDbContext context, 
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            IAiChatService aiChatService,
            IEmailSender emailSender,
            Microsoft.AspNetCore.SignalR.IHubContext<MedLinkPortal.Hubs.ChatHub> hubContext,
            Services.INotificationService notificationService,
            IConfiguration configuration,
            ILogger<DashboardController> logger,
            INeuralReportService reportService,
            IMemoryCache cache,
            IDbContextFactory<ApplicationDbContext> contextFactory,
            ICloudinaryService cloudinaryService,
            Services.PlatformSettingsService platformSettings,
            IMessageValidationService messageValidation,
            IAdminGovernanceService governance)
        {
            _context = context;
            _userManager = userManager;
            _signInManager = signInManager;
            _aiChatService = aiChatService;
            _emailSender = emailSender;
            _hubContext = hubContext;
            _notificationService = notificationService;
            _configuration = configuration;
            _logger = logger;
            _reportService = reportService;
            _cache = cache;
            _contextFactory = contextFactory;
            _cloudinaryService = cloudinaryService;
            _platformSettings = platformSettings;
            _messageValidation = messageValidation;
            _governance = governance;
        }

        public async Task<IActionResult> Index()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "overview";
            return View(model);
        }

        public async Task<IActionResult> Appointments()
        {
            var userId = _userManager.GetUserId(User);
            var model = await GetBaseModelAsync();
            model.ActiveTab = "appointments";
            
            // In a real app, medications and records would also be filtered by UserId
            // For now, focusing on Appointments as requested
            return View(model);
        }

        public async Task<IActionResult> HealthRecords()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "records";
            // AvailableDoctors is now populated in GetBaseModel
            return View(model);
        }

        public async Task<IActionResult> AiDoctor()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "ai-doctor";
            ViewData["HeaderTitle"] = "AI Doctor Consultant";
            ViewData["HeaderSubtitle"] = "Describe symptoms and get guided next steps.";
            return View(model);
        }

        [HttpGet]
        public async Task<IActionResult> GetAiDoctorHistory()
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            var history = await _aiChatService.GetChatHistoryAsync(userId);
            return Json(history.Select(message => new
            {
                role = message.Role,
                content = message.Content,
                timestamp = message.Timestamp
            }));
        }

        [HttpPost]
        [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("ai")]
        public async Task<IActionResult> SendAiDoctorMessage([FromBody] AiDoctorChatRequest request)
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            var message = request?.Message?.Trim();
            if (string.IsNullOrEmpty(message))
            {
                return BadRequest(new { reply = "Message cannot be empty." });
            }

            var response = await _aiChatService.ProcessMessageAsync(userId, message);
            return Json(new
            {
                reply = response.Reply,
                isComplete = response.IsComplete,
                suggestedDoctors = response.SuggestedDoctors.Select(doctor => new
                {
                    id = doctor.Id,
                    name = doctor.Name,
                    specialty = doctor.Specialty,
                    image = doctor.Image,
                    rating = doctor.Rating,
                    hospitalAffiliations = doctor.HospitalAffiliations,
                    clinicName = doctor.ClinicName,
                    availability = doctor.Availability,
                    online = doctor.Online,
                    isInConsultation = doctor.IsInConsultation,
                    isInstantAvailable = doctor.Online && !doctor.IsInConsultation,
                    consultationFee = doctor.User != null ? doctor.User.ConsultationFee : 2000
                })
            });
        }

        [HttpPost]
        public async Task<IActionResult> ClearAiDoctorHistory()
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();

            await _aiChatService.ClearHistoryAsync(userId);
            return Json(new { success = true });
        }

        public async Task<IActionResult> AIAnalysis(bool refresh = false)
        {
            var user = await _userManager.GetUserAsync(User);
            var patientName = user != null ? $"{user.FirstName} {user.LastName}".Trim() : "Patient";
            if (string.IsNullOrWhiteSpace(patientName)) patientName = "Patient";

            var model = await GetBaseModelAsync();
            model.ActiveTab = "overview";

            HealthAnalysisInput? input = null;
            if (TempData["HealthInputJson"] is string inputJson && !string.IsNullOrWhiteSpace(inputJson))
            {
                try { input = System.Text.Json.JsonSerializer.Deserialize<HealthAnalysisInput>(inputJson); } catch { }
            }

            if (input == null && user != null)
            {
                _cache.TryGetValue($"health_input_{user.Id}", out input);
            }

            if (input != null)
            {
                if (user != null)
                    _cache.Set($"health_input_{user.Id}", input, TimeSpan.FromHours(24));

                var reportCacheKey = $"health_report_{user?.Id ?? "anon"}";
                if (!refresh && _cache.TryGetValue(reportCacheKey, out AIHealthReport? cachedReport) && cachedReport != null && cachedReport.IsAiGenerated)
                {
                    model.AIReport = cachedReport;
                }
                else
                {
                    try
                    {
                        var aiReport = await _aiChatService.GenerateHealthAnalysisAsync(input, patientName);
                        _cache.Set(reportCacheKey, aiReport, TimeSpan.FromHours(12));
                        model.AIReport = aiReport;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "AI health analysis generation failed");
                        model.AIReport = new AIHealthReport
                        {
                            IsAiGenerated = false,
                            AiError = ex.Message
                        };
                    }
                }
            }
            else
            {
                model.AIReport = null;
            }

            return View(model);
        }

        private AIHealthReport GetDefaultAIReport(List<DashboardVital> vitals)
        {
            return new AIHealthReport
            {
                OverallScore = 78,
                StatusLabel = "Good",
                StatusColor = "blue",
                Summary = "Complete the Neural Input Matrix to receive your personalized AI health analysis. Your biometric data enables precise, multi-dimensional health insights.",
                ResilienceTrend = "—",
                Vitals = vitals ?? new List<DashboardVital>(),
                DailyTips = new List<DailyTip>
                {
                    new DailyTip { Title = "Hydration Focus", Description = "Drink 2.5–3L of water daily for optimal cellular function and metabolic health.", Icon = "droplets", Color = "blue" },
                    new DailyTip { Title = "Morning Sunlight", Description = "15 minutes of morning sun boosts Vitamin D and sets your circadian rhythm.", Icon = "sun", Color = "amber" },
                    new DailyTip { Title = "Sleep Hygiene", Description = "Consistent 10 PM wind-down recommended for hormonal synergy and recovery.", Icon = "moon", Color = "indigo" }
                },
                DietPlan = new List<MealPlan>
                {
                    new MealPlan { MealTime = "Breakfast", FoodItems = "Oatmeal with chia seeds, boiled eggs, green tea", NutritionalValue = "High Fiber, Protein", Icon = "coffee" },
                    new MealPlan { MealTime = "Lunch", FoodItems = "Grilled chicken, brown rice, salad with olive oil", NutritionalValue = "Lean Protein, Healthy Fats", Icon = "utensils" },
                    new MealPlan { MealTime = "Dinner", FoodItems = "Daal, sabzi, 2 chapati, yogurt", NutritionalValue = "Iron, Vitamins, Probiotics", Icon = "moon" },
                    new MealPlan { MealTime = "Snack", FoodItems = "Greek yogurt with almonds and honey", NutritionalValue = "Probiotics, Healthy Fats", Icon = "apple" }
                },
                Protocols = new List<ClinicalProtocol>
                {
                    new ClinicalProtocol { Title = "Daily Activity", Description = "Target 8,000 steps daily for cardiovascular resilience.", ActionText = "Set Reminder", Color = "emerald", Icon = "activity" },
                    new ClinicalProtocol { Title = "Sleep Protocol", Description = "Consistent 7-8 hour sleep cycle for hormonal and metabolic health.", ActionText = "View Sleep Map", Color = "blue", Icon = "moon" }
                }
            };
        }

        public async Task<IActionResult> DownloadReport()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction("Login", "Account", new { area = "Identity" });

            var patientName = $"{user.FirstName} {user.LastName}".Trim();
            if (string.IsNullOrWhiteSpace(patientName)) patientName = user.Email ?? "Patient";

            AIHealthReport report;

            // Try to get real cached AI report or regenerate from real AI
            if (_cache.TryGetValue($"health_report_{user.Id}", out AIHealthReport? cachedReport) && cachedReport != null && cachedReport.IsAiGenerated)
            {
                report = cachedReport;
            }
            else if (_cache.TryGetValue($"health_input_{user.Id}", out HealthAnalysisInput? cachedInput) && cachedInput != null)
            {
                report = await _aiChatService.GenerateHealthAnalysisAsync(cachedInput, patientName);
                _cache.Set($"health_report_{user.Id}", report, TimeSpan.FromHours(12));
            }
            else
            {
                return RedirectToAction("HealthAnalysisInput");
            }

            var pdfBytes = _reportService.GenerateReport(report, patientName);
            return File(pdfBytes, "application/pdf", $"MedLink_HealthReport_{DateTime.Now:yyyyMMdd}.pdf");
        }

        public async Task<IActionResult> HealthAnalysisInput()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "overview";
            return View(model);
        }

        [HttpPost]
        [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("ai")]
        public async Task<IActionResult> ProcessHealthAnalysis(HealthAnalysisInput input)
        {
            var user = await _userManager.GetUserAsync(User);

            if (input.Age <= 0) input.Age = 25;
            if (input.Weight <= 0) input.Weight = 70;
            if (input.Height <= 0) input.Height = 170;
            input.Gender ??= "Male";
            input.ActivityLevel ??= "moderate";
            input.DietPreference ??= "balanced";
            input.Symptoms ??= "";
            input.HealthGoals ??= "";

            if (user != null)
            {
                _cache.Set($"health_input_{user.Id}", input, TimeSpan.FromHours(24));
                _cache.Remove($"health_report_{user.Id}");
                _cache.Remove($"sleep_data_{user.Id}");
            }

            // Store serialized JSON string in TempData (avoids CookieTempDataProvider double serialization crash)
            TempData["HealthInputJson"] = System.Text.Json.JsonSerializer.Serialize(input);

            return RedirectToAction("AIProcessing");
        }

        public async Task<IActionResult> AIProcessing()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "overview";

            TempData.Keep("HealthInputJson");

            return View(model);
        }

        public async Task<IActionResult> SleepMap(bool refresh = false)
        {
            var user = await _userManager.GetUserAsync(User);
            var patientName = user != null ? $"{user.FirstName} {user.LastName}".Trim() : "Patient";
            if (string.IsNullOrWhiteSpace(patientName)) patientName = "Patient";

            var model = await GetBaseModelAsync();
            model.ActiveTab = "overview";

            var sleepCacheKey = $"sleep_data_{user?.Id ?? "anon"}";
            SleepData? sleepData = null;

            if (!refresh && _cache.TryGetValue(sleepCacheKey, out SleepData? cachedSleep) && cachedSleep != null && cachedSleep.IsAiGenerated)
            {
                sleepData = cachedSleep;
            }
            else
            {
                HealthAnalysisInput? input = null;
                if (user != null)
                {
                    _cache.TryGetValue($"health_input_{user.Id}", out input);
                }

                input ??= new HealthAnalysisInput
                {
                    Age = user?.DateOfBirth.HasValue == true ? Math.Max(1, (int)((DateTime.Now - user.DateOfBirth.Value).TotalDays / 365)) : 25,
                    Weight = 70,
                    Height = 170,
                    Gender = user?.Gender ?? "Male",
                    ActivityLevel = "moderate",
                    DietPreference = "balanced",
                    Symptoms = "",
                    HealthGoals = "General wellness"
                };

                try
                {
                    sleepData = await _aiChatService.GenerateSleepAnalysisAsync(input, patientName);
                    _cache.Set(sleepCacheKey, sleepData, TimeSpan.FromHours(12));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "AI sleep analysis generation failed");
                    sleepData = new SleepData
                    {
                        IsAiGenerated = false,
                        AiError = ex.Message
                    };
                }
            }

            ViewBag.SleepData = sleepData;
            return View(model);
        }

        private SleepData GetDefaultSleepDataFallback()
        {
            var today = DateTime.Now;
            return new SleepData
            {
                OverallSleepScore = 79,
                SleepQuality = "Fair",
                CircadianData = new CircadianRhythm { Chronotype = "Intermediate", OptimalBedTime = "10:30 PM", OptimalWakeTime = "6:30 AM", CircadianAlignment = 82 },
                SleepStages = new SleepStages { RemPercentage = 20.0, DeepPercentage = 17.0, LightPercentage = 58.0, AwakePercentage = 5.0 },
                HygieneScore = new SleepHygieneScore
                {
                    OverallScore = 76,
                    Factors = new List<HygieneFactor>
                    {
                        new HygieneFactor { Name = "Sleep Schedule Consistency", Score = 85, Status = "Good", Recommendation = "Keep consistent bedtime" },
                        new HygieneFactor { Name = "Sleep Duration", Score = 80, Status = "Good", Recommendation = "Target 7-9 hours nightly" },
                        new HygieneFactor { Name = "Sleep Environment", Score = 70, Status = "Needs Improvement", Recommendation = "Keep room dark and cool" },
                        new HygieneFactor { Name = "Pre-Sleep Routine", Score = 65, Status = "Needs Improvement", Recommendation = "Avoid screens 1 hour before bed" },
                        new HygieneFactor { Name = "Physical Activity", Score = 80, Status = "Good", Recommendation = "Regular exercise improves sleep quality" }
                    }
                },
                WeeklyPattern = Enumerable.Range(0, 7).Select(i =>
                {
                    var d = today.AddDays(-6 + i);
                    var hours = 6.5 + (i % 3) * 0.5;
                    return new SleepDayData
                    {
                        DayName = d.ToString("ddd"),
                        Date = d.ToString("MMM d"),
                        TotalHours = hours,
                        QualityScore = (int)(70 + (hours - 6.5) * 10),
                        BedTime = "11:00 PM",
                        WakeTime = "6:30 AM",
                        Interruptions = 2
                    };
                }).ToList(),
                Insights = new List<SleepInsight>
                {
                    new SleepInsight { Title = "Improve Sleep Consistency", Description = "Sleep and wake at the same time daily to strengthen your circadian rhythm.", Icon = "clock", Priority = "High", Color = "emerald" },
                    new SleepInsight { Title = "Optimize REM Sleep", Description = "Avoid heavy meals 3 hours before bed to maximize deep and REM sleep quality.", Icon = "brain", Priority = "Medium", Color = "blue" },
                    new SleepInsight { Title = "Reduce Interruptions", Description = "Limit fluid intake 2 hours before sleep to reduce nighttime awakenings.", Icon = "alert-circle", Priority = "Medium", Color = "amber" },
                    new SleepInsight { Title = "Morning Light Exposure", Description = "Get 10 minutes of natural light after waking to anchor your sleep-wake cycle.", Icon = "sun", Priority = "Low", Color = "slate" }
                }
            };
        }

        public async Task<IActionResult> Consultations()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "appointments"; // Reusing the appointments tab context
            ViewData["HeaderTitle"] = "Consultation History";
            ViewData["HeaderSubtitle"] = "Review and access all your past and upcoming medical sessions.";
            return View(model);
        }

        // Reminder Management Actions
        public async Task<IActionResult> SetReminder()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "overview";
            
            // Get user's active reminders
            var userId = _userManager.GetUserId(User);
            var reminders = await _context.Reminders
                .Where(r => r.UserId == userId && r.IsActive && !r.IsCompleted)
                .OrderBy(r => r.ScheduledTime)
                .ToListAsync();
            
            ViewBag.ActiveReminders = reminders.Select(r => new ReminderViewModel
            {
                Id = r.Id,
                Title = r.Title,
                Description = r.Description,
                ReminderType = r.ReminderType,
                ScheduledTime = r.ScheduledTime,
                IsRecurring = r.IsRecurring,
                RecurrencePattern = r.RecurrencePattern,
                IsActive = r.IsActive,
                IsCompleted = r.IsCompleted,
                FormattedTime = r.ScheduledTime.ToString("MMM dd, yyyy hh:mm tt"),
                TimeUntil = GetTimeUntilReminder(r.ScheduledTime)
            }).ToList();
            
            return View(model);
        }

        [HttpPost]
        public async Task<IActionResult> CreateReminder(CreateReminderModel model)
        {
            if (!ModelState.IsValid)
            {
                return RedirectToAction("SetReminder");
            }

            var userId = _userManager.GetUserId(User);
            var reminder = new Reminder
            {
                UserId = userId,
                Title = model.Title,
                Description = model.Description,
                ReminderType = model.ReminderType,
                ScheduledTime = model.ScheduledTime,
                IsRecurring = model.IsRecurring,
                RecurrencePattern = model.RecurrencePattern,
                IsActive = true,
                IsCompleted = false,
                CreatedAt = DateTime.Now
            };

            _context.Reminders.Add(reminder);
            await _context.SaveChangesAsync();

            return RedirectToAction("SetReminder");
        }

        [HttpPost]
        public async Task<IActionResult> CompleteReminder(int id)
        {
            var userId = _userManager.GetUserId(User);
            var reminder = await _context.Reminders
                .FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId);

            if (reminder != null)
            {
                reminder.IsCompleted = true;
                reminder.CompletedAt = DateTime.Now;
                await _context.SaveChangesAsync();
            }

            return RedirectToAction("SetReminder");
        }

        [HttpPost]
        public async Task<IActionResult> DeleteReminder(int id)
        {
            var userId = _userManager.GetUserId(User);
            var reminder = await _context.Reminders
                .FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId);

            if (reminder != null)
            {
                _context.Reminders.Remove(reminder);
                await _context.SaveChangesAsync();
            }

            return RedirectToAction("SetReminder");
        }

        private string GetTimeUntilReminder(DateTime scheduledTime)
        {
            var timeSpan = scheduledTime - DateTime.Now;
            
            if (timeSpan.TotalMinutes < 0)
                return "Overdue";
            if (timeSpan.TotalMinutes < 60)
                return $"{(int)timeSpan.TotalMinutes}m";
            if (timeSpan.TotalHours < 24)
                return $"{(int)timeSpan.TotalHours}h";
            if (timeSpan.TotalDays < 7)
                return $"{(int)timeSpan.TotalDays}d";
            
            return scheduledTime.ToString("MMM dd");
        }

        public async Task<IActionResult> Messages(int? doctorId)
        {
            var userId = _userManager.GetUserId(User);
            var model = await GetBaseModelAsync();
            model.ActiveTab = "messages";

            var today = DateTime.UtcNow.Date;

            // Fetch patient's active appointments
            var patientAppointments = await _context.Appointments
                .Where(a => a.UserId == userId && a.Status != "Cancelled" && a.Status != "Rejected")
                .ToListAsync();

            var appointedDoctorIds = patientAppointments.Select(a => a.DoctorId).Distinct().ToList();

            // Only show doctors with whom the patient has an appointment
            model.AvailableDoctors = model.AvailableDoctors
                .Where(d => appointedDoctorIds.Contains(d.Id))
                .ToList();

            // Map appointment status for each appointed doctor
            var docStatusDict = new Dictionary<int, object>();
            foreach (var doc in model.AvailableDoctors)
            {
                var docAppts = patientAppointments.Where(a => a.DoctorId == doc.Id).ToList();
                var todayAppt = docAppts.FirstOrDefault(a => a.AppointmentDate.Date == today);
                if (todayAppt != null)
                {
                    docStatusDict[doc.Id] = new
                    {
                        canChat = true,
                        status = "active_today",
                        date = todayAppt.AppointmentDate.ToString("yyyy-MM-dd"),
                        displayDate = todayAppt.AppointmentDate.ToString("MMM dd, yyyy"),
                        time = todayAppt.TimeSlot
                    };
                }
                else
                {
                    var upcoming = docAppts.Where(a => a.AppointmentDate.Date > today).OrderBy(a => a.AppointmentDate).FirstOrDefault();
                    if (upcoming != null)
                    {
                        docStatusDict[doc.Id] = new
                        {
                            canChat = false,
                            status = "upcoming",
                            date = upcoming.AppointmentDate.ToString("yyyy-MM-dd"),
                            displayDate = upcoming.AppointmentDate.ToString("MMM dd, yyyy"),
                            time = upcoming.TimeSlot
                        };
                    }
                    else
                    {
                        var past = docAppts.OrderByDescending(a => a.AppointmentDate).FirstOrDefault();
                        docStatusDict[doc.Id] = new
                        {
                            canChat = false,
                            status = "past",
                            date = past?.AppointmentDate.ToString("yyyy-MM-dd"),
                            displayDate = past?.AppointmentDate.ToString("MMM dd, yyyy"),
                            time = past?.TimeSlot
                        };
                    }
                }
            }
            ViewBag.DoctorAppointmentStatus = docStatusDict;

            // If a doctor is selected, check if valid
            if (doctorId.HasValue)
            {
                if (appointedDoctorIds.Contains(doctorId.Value))
                {
                    var selectedDoc = model.AvailableDoctors.FirstOrDefault(d => d.Id == doctorId.Value) 
                                      ?? _context.Doctors.Find(doctorId.Value);
                    if (selectedDoc != null)
                    {
                        ViewBag.SelectedDoctorId = doctorId;
                        ViewBag.SelectedDoctorName = selectedDoc.Name;
                        ViewBag.SelectedDoctorImage = selectedDoc.Image;
                    }
                }
                else
                {
                    ViewBag.SelectedDoctorId = null;
                }
            }

            return View(model);
        }

        [HttpGet]
        public async Task<IActionResult> GetConversation(int? doctorId, string? otherUserId)
        {
            var userId = _userManager.GetUserId(User);
            
            IQueryable<ChatMessage> query = _context.ChatMessages;
            
            if (doctorId.HasValue && doctorId.Value > 0)
            {
                query = query.Where(m => (m.SenderId == userId && m.DoctorId == doctorId) || 
                                       (m.ReceiverId == userId && m.DoctorId == doctorId));
            }
            else if (!string.IsNullOrEmpty(otherUserId))
            {
                query = query.Where(m => (m.SenderId == userId && m.ReceiverId == otherUserId) || 
                                       (m.SenderId == otherUserId && m.ReceiverId == userId));
            }
            else
            {
                return Json(new List<object>());
            }

            var messages = await query.OrderBy(m => m.Timestamp).ToListAsync();

            // Mark received messages as read
            var unreadMessages = messages.Where(m => m.ReceiverId == userId && !m.IsRead).ToList();
            if (unreadMessages.Any())
            {
                foreach (var m in unreadMessages) m.IsRead = true;
                await _context.SaveChangesAsync();
            }

            var projectedMessages = messages.Select(m => new {
                m.Id,
                m.Content,
                m.SenderId,
                m.Timestamp,
                AttachmentUrl = m.AttachmentUrl,
                m.AttachmentType,
                m.AttachmentName,
                m.MessageType,
                m.IsRead,
                m.IsDeleted,
                IsMe = m.SenderId == userId
            }).ToList();

            return Json(projectedMessages);
        }

        [HttpPost]
        public async Task<IActionResult> ShareAnalysis(int doctorId, int analysisId)
        {
            var userId = _userManager.GetUserId(User);
            var analysis = await _context.AIAnalyses.FindAsync(analysisId);
            if (analysis == null) return Json(new { success = false, message = "Analysis not found" });

            // Ensure analysis belongs to user
            if (analysis.UserId != userId) return Json(new { success = false, message = "Access denied" });

            var content = System.Text.Json.JsonSerializer.Serialize(new {
                type = "AI_REPORT",
                fileName = analysis.FileName,
                status = analysis.Status,
                summary = analysis.AnalysisResult,
                analysisId = analysis.Id,
                timestamp = analysis.CreatedAt
            });

            var message = new ChatMessage
            {
                SenderId = userId,
                ReceiverId = "doctor_" + doctorId,
                DoctorId = doctorId,
                Content = content,
                Timestamp = DateTime.UtcNow,
                IsRead = false,
                MessageType = "AI_Report",
                AttachmentName = "AI_Analysis_" + analysis.FileName,
                AttachmentType = "Document"
            };

            _context.ChatMessages.Add(message);
            await _context.SaveChangesAsync();

            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> SendMessage(int? doctorId, string? receiverId, string content, IFormFile? attachment)
        {
            var userId = _userManager.GetUserId(User);
            string finalReceiverId = receiverId ?? "";
            int? finalDoctorId = doctorId;

            if (doctorId.HasValue && doctorId.Value > 0)
            {
                var doctor = await _context.Doctors.FindAsync(doctorId);
                finalReceiverId = doctor?.UserId ?? "";
            }

            // APPOINTMENT DAY ACCESS CHECK
            var today = DateTime.UtcNow.Date;
            var hasTodayAppointment = await _context.Appointments
                .AnyAsync(a => a.AppointmentDate.Date == today &&
                               a.Status != "Cancelled" && a.Status != "Rejected" &&
                               (
                                   (a.UserId == userId && (a.DoctorId == finalDoctorId || (_context.Doctors.Any(d => d.Id == a.DoctorId && d.UserId == finalReceiverId)))) ||
                                   (a.UserId == finalReceiverId && (a.DoctorId == finalDoctorId || (_context.Doctors.Any(d => d.Id == a.DoctorId && d.UserId == userId))))
                               ));

            if (!hasTodayAppointment)
            {
                return Json(new { success = false, message = "Messaging is only allowed on your scheduled appointment day." });
            }

            if (!string.IsNullOrEmpty(userId))
            {
                var (isMuted, muteReason) = await _governance.GetChatMuteStatusAsync(userId);
                if (isMuted)
                {
                    return Json(new { success = false, message = $"Your messaging access has been restricted by Admin.{(string.IsNullOrWhiteSpace(muteReason) ? "" : " Reason: " + muteReason)}" });
                }
            }

            var (isValid, validationError) = _messageValidation.ValidateMessage(content);
            if (!isValid)
            {
                await _governance.LogViolationAsync(userId ?? "", finalReceiverId, content ?? "", validationError, "PatientWebChat");
                return Json(new { success = false, message = validationError });
            }

            var message = new ChatMessage
            {
                SenderId = userId,
                ReceiverId = finalReceiverId,
                DoctorId = finalDoctorId,
                Content = content,
                Timestamp = DateTime.UtcNow,
                IsRead = false
            };

            if (attachment != null)
            {
                var attachUrl = attachment.ContentType.StartsWith("image/")
                    ? await _cloudinaryService.UploadImageAsync(attachment, "chat_attachments")
                    : await _cloudinaryService.UploadRawFileAsync(attachment, "chat_attachments");

                if (!string.IsNullOrEmpty(attachUrl))
                {
                    message.AttachmentUrl = attachUrl;
                    message.AttachmentName = attachment.FileName;
                    message.AttachmentType = attachment.ContentType.Contains("image") ? "image" :
                                           attachment.ContentType.Contains("video") ? "video" : "document";
                }
            }

            _context.ChatMessages.Add(message);
            await _context.SaveChangesAsync();

            // Notify via SignalR
            var senderName = User.Identity?.Name?.Split('@')[0] ?? "User";
            var type = message.AttachmentType?.ToLower() ?? "text";
            await _hubContext.Clients.User(finalReceiverId).SendAsync("ReceiveMessage", senderName, message.Content ?? "", type, message.AttachmentUrl, message.AttachmentName, userId);

            // Create and Send Real-time Notification
            string displayContent = message.Content ?? (attachment != null ? $"Sent an {message.AttachmentType}" : "New Message");
            await _notificationService.NotifyUserAsync(finalReceiverId, 
                NotificationType.NewMessageReceived,
                $"New Message from {senderName}", 
                displayContent.Length > 50 ? displayContent.Substring(0, 47) + "..." : displayContent, 
                "message-square", "blue");

            return Json(new { success = true, message = message });
        }

        [HttpPost]
        public async Task<IActionResult> EditMessage(int messageId, string content)
        {
            var userId = _userManager.GetUserId(User);
            var message = await _context.ChatMessages.FindAsync(messageId);

            if (message == null || message.SenderId != userId || message.IsDeleted)
                return Json(new { success = false, error = "Forbidden or not found" });

            message.Content = content;
            await _context.SaveChangesAsync();
            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> DeleteMessage(int messageId, string deleteType)
        {
            var userId = _userManager.GetUserId(User);
            var message = await _context.ChatMessages.FindAsync(messageId);

            if (message == null) return Json(new { success = false });

            if (deleteType == "everyone")
            {
                if (message.SenderId != userId) return Json(new { success = false, error = "Forbidden" });
                message.IsDeleted = true;
                message.DeletedBy = "Everyone";
            }
            else
            {
                // Delete for me - in a real app we'd need a mapping table for per-user visibility
                // For this demo, we'll just hide it if it's "deleted for me" by the sender
                if (message.SenderId == userId)
                {
                    message.IsDeleted = true;
                    message.DeletedBy = "Me";
                }
            }

            await _context.SaveChangesAsync();
            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> LogCall(int doctorId, string callType)
        {
            var userId = _userManager.GetUserId(User);
            var doctor = await _context.Doctors.FindAsync(doctorId);
            var receiverId = doctor?.UserId ?? "";

            var message = new ChatMessage
            {
                SenderId = userId,
                ReceiverId = receiverId,
                DoctorId = doctorId,
                MessageType = "Call",
                Content = $"Voice call started at {DateTime.UtcNow.AddHours(5):HH:mm}", // Still showing local-ish hours for text but saving UTC
                Timestamp = DateTime.UtcNow,
                IsRead = true
            };

            if (callType == "video")
            {
                message.Content = $"Video call started at {DateTime.UtcNow.AddHours(5):HH:mm}";
            }


            _context.ChatMessages.Add(message);
            await _context.SaveChangesAsync();

            // Notify via SignalR
            var senderName = User.Identity?.Name?.Split('@')[0] ?? "User";
            await _hubContext.Clients.User(receiverId).SendAsync("ReceiveMessage", senderName, message.Content, "Call", null, null, userId);

            return Json(new { success = true, message = message });
        }






        public async Task<IActionResult> AIDiagnosticLab()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "ai-lab";
            return View(model);
        }

        public async Task<IActionResult> LiveTriage()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "overview"; // Or a new one if sidebar needs highlight
            return View(model);
        }

        [HttpPost]
        public async Task<IActionResult> PerformLiveTriage(string symptoms, string duration, int intensity)
        {
            try
            {
                var userId = _userManager.GetUserId(User);
                if (string.IsNullOrEmpty(userId))
                    return Json(new { success = false, message = "Unauthorized" });

                string summary = $"Symptoms: {symptoms} for {duration}. Priority based on intensity {intensity}/10.";
                string priority = intensity > 7 ? "Emergency" : (intensity > 4 ? "High" : "Medium");
                string specialty = "General Practitioner";

                var symptomsLower = (symptoms ?? string.Empty).ToLower();
                if (symptomsLower.Contains("chest") || symptomsLower.Contains("breath") || symptomsLower.Contains("heart") || symptomsLower.Contains("dil"))
                    specialty = "Cardiology";
                else if (symptomsLower.Contains("head") || symptomsLower.Contains("sar") || symptomsLower.Contains("dizzy") || symptomsLower.Contains("faint"))
                    specialty = "Neurology";
                else if (symptomsLower.Contains("bleed") || symptomsLower.Contains("cut") || symptomsLower.Contains("wound") || symptomsLower.Contains("burn"))
                    specialty = "Dermatology";
                else if (symptomsLower.Contains("allerg") || symptomsLower.Contains("rash") || symptomsLower.Contains("itch"))
                    specialty = "Allergy/Immunology";
                else if (symptomsLower.Contains("pait") || symptomsLower.Contains("stomach") || symptomsLower.Contains("pain") || symptomsLower.Contains("vomit"))
                    specialty = "Gastroenterology";

                var sessionId = Guid.NewGuid().ToString();

                // Find first available ONLINE doctor matching specialty
                var doctor = await _context.Doctors
                    .Where(d => d.Online && (d.Specialty.ToLower() == specialty.ToLower() || d.Description.ToLower().Contains(specialty.ToLower())))
                    .FirstOrDefaultAsync();

                // Fallback to any ONLINE doctor
                if (doctor == null)
                    doctor = await _context.Doctors.Where(d => d.Online).FirstOrDefaultAsync();

                var triedIds = new System.Collections.Generic.List<int>();
                if (doctor != null) triedIds.Add(doctor.Id);

                var triageRecord = new TriageRequest
                {
                    SessionId = sessionId,
                    PatientUserId = userId,
                    Symptoms = symptoms ?? string.Empty,
                    Duration = duration ?? string.Empty,
                    Intensity = intensity,
                    Priority = priority,
                    Specialty = specialty,
                    AssignedDoctorId = doctor?.Id,
                    AssignedDoctorUserId = doctor?.UserId,
                    DoctorResponseDeadline = doctor != null ? DateTime.UtcNow.AddSeconds(60) : (DateTime?)null,
                    TriedDoctorIds = JsonSerializer.Serialize(triedIds),
                    Status = doctor != null ? TriageStatus.Pending : TriageStatus.NoDoctorAvailable,
                    CreatedAt = DateTime.UtcNow
                };

                _context.TriageRequests.Add(triageRecord);
                await _context.SaveChangesAsync();

                if (doctor == null)
                {
                    return Json(new
                    {
                        success = true,
                        noDoctorAvailable = true,
                        pending = false,
                        sessionId = sessionId,
                        remainingSeconds = 0,
                        analysis = new
                        {
                            priority,
                            specialty,
                            summary = $"Your symptoms suggest {specialty} care is needed. All specialists are currently offline.",
                            estimatedWait = "No doctors online"
                        },
                        doctor = (object?)null
                    });
                }

                // Notify assigned doctor
                if (!string.IsNullOrEmpty(doctor.UserId))
                {
                    await _notificationService.NotifyUserAsync(
                        doctor.UserId,
                        NotificationType.TriageRequestReceived,
                        "🚨 Urgent Triage Request",
                        $"Patient needs immediate {specialty} attention. Symptoms: {symptoms}. Priority: {priority}. You have 60 seconds to accept.",
                        "alert-triangle",
                        "red",
                        new System.Collections.Generic.Dictionary<string, string>
                        {
                            { "type", "triage_request" },
                            { "sessionId", sessionId },
                            { "priority", priority },
                            { "specialty", specialty }
                        }
                    );
                }

                return Json(new
                {
                    success = true,
                    noDoctorAvailable = false,
                    pending = true,
                    sessionId = sessionId,
                    remainingSeconds = 60,
                    analysis = new
                    {
                        priority,
                        specialty,
                        summary,
                        estimatedWait = "60 seconds"
                    },
                    doctor = new
                    {
                        id = doctor.Id,
                        userId = doctor.UserId ?? "",
                        name = doctor.Name,
                        specialty = doctor.Specialty,
                        qualification = doctor.Qualification ?? doctor.Description ?? "Specialist Consultant",
                        image = doctor.Image ?? $"https://ui-avatars.com/api/?name={Uri.EscapeDataString(doctor.Name)}&background=random"
                    }
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetScanUsage()
        {
            var userId = _userManager.GetUserId(User);
            var today = DateTime.UtcNow.Date;
            var todayScans = await _context.AIAnalyses
                .CountAsync(a => a.UserId == userId && a.CreatedAt >= today && a.CreatedAt < today.AddDays(1));

            var renewsAt = today.AddDays(1);
            var timeLeft = renewsAt - DateTime.UtcNow;

            return Json(new
            {
                scansUsed = todayScans,
                scansRemaining = Math.Max(0, 3 - todayScans),
                dailyLimit = 3,
                renewsAt = renewsAt.ToString("o"),
                renewsInHours = (int)timeLeft.TotalHours,
                renewsInMinutes = (int)timeLeft.TotalMinutes % 60,
                limitReached = todayScans >= 3
            });
        }

        [HttpPost]
        public async Task<IActionResult> AnalyzeFile(IFormFile file)
        {
            var userId = _userManager.GetUserId(User);
            if (file == null || file.Length == 0) return Json(new { success = false, message = "No file uploaded." });

            // ── Daily Scan Limit: 3 scans per user per UTC day ──
            var today = DateTime.UtcNow.Date;
            var todayScans = await _context.AIAnalyses
                .CountAsync(a => a.UserId == userId && a.CreatedAt >= today && a.CreatedAt < today.AddDays(1));

            if (todayScans >= 3)
            {
                var renewsAt = today.AddDays(1);
                var timeLeft = renewsAt - DateTime.UtcNow;
                return Json(new
                {
                    success = false,
                    limitReached = true,
                    message = "Daily scan limit reached (3/3). Your limit resets at midnight.",
                    renewsAt = renewsAt.ToString("o"),
                    renewsInHours = (int)timeLeft.TotalHours,
                    renewsInMinutes = (int)timeLeft.TotalMinutes % 60,
                    scansUsed = todayScans,
                    dailyLimit = 3
                });
            }

            try 
            {
                // 1. Upload to Cloudinary
                var uploadedUrl = await _cloudinaryService.UploadRawFileAsync(file, "ai_analyses");
                string filePath = uploadedUrl ?? "/ai_uploads/" + file.FileName;

                // 2. Read file bytes for AI Vision / Document Analysis
                byte[] fileBytes;
                using (var memoryStream = new MemoryStream())
                {
                    await file.CopyToAsync(memoryStream);
                    fileBytes = memoryStream.ToArray();
                }

                // 3. Real AI Diagnostic Lab analysis (strictly no-medicine, specialist-only guidance)
                var aiResult = await _aiChatService.AnalyzeDiagnosticFileAsync(file.FileName, file.ContentType ?? "", fileBytes);
                string status = aiResult.RiskStatus;
                string analysisText = $"{aiResult.Summary}\nRisk Assessment: {aiResult.RiskStatus}\nNext Steps: {aiResult.NextSteps}";

                // 4. Save to Database
                var analysis = new AIAnalysis
                {
                    UserId = userId,
                    FileName = file.FileName,
                    FilePath = filePath,
                    FileType = file.ContentType.Contains("image") ? "Imaging" : "Report",
                    Status = status,
                    AnalysisResult = analysisText,
                    CreatedAt = DateTime.UtcNow
                };

                _context.AIAnalyses.Add(analysis);
                await _context.SaveChangesAsync();

                // Notify user that analysis is complete
                await _notificationService.CreateAndSendNotificationAsync(userId, 
                    "AI Analysis Complete", 
                    $"Your file '{file.FileName}' has been analyzed with status: {status}.", 
                    "brain", status == "Critical" ? "rose" : "emerald");

                // Return updated scan count along with result
                var newScansUsed = todayScans + 1;
                var renewsAtSuccess = today.AddDays(1);
                var timeLeftSuccess = renewsAtSuccess - DateTime.UtcNow;

                return Json(new
                {
                    success = true,
                    analysis = analysis,
                    recommendedSpecialty = aiResult.RecommendedSpecialty,
                    suggestedDoctors = aiResult.SuggestedDoctors.Select(d => new
                    {
                        id = d.Id,
                        name = d.Name,
                        specialty = d.Specialty,
                        image = d.Image,
                        rating = d.Rating,
                        online = d.Online,
                        isInConsultation = d.IsInConsultation,
                        consultationFee = d.User != null ? d.User.ConsultationFee : 2000
                    }),
                    scansUsed = newScansUsed,
                    scansRemaining = Math.Max(0, 3 - newScansUsed),
                    dailyLimit = 3,
                    renewsAt = renewsAtSuccess.ToString("o"),
                    renewsInHours = (int)timeLeftSuccess.TotalHours,
                    renewsInMinutes = (int)timeLeftSuccess.TotalMinutes % 60,
                    limitReached = newScansUsed >= 3
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        public async Task<IActionResult> Settings()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "settings";
            ViewData["VapidPublicKey"] = _configuration["Vapid:PublicKey"];
            return View(model);
        }
        
        public async Task<IActionResult> Doctors()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "doctors";
            return View(model);
        }

        [HttpGet]
        public async Task<IActionResult> GetDoctorsList()
        {
            var doctors = await _context.Doctors
                .Select(d => new { d.Id, d.Name, Specialization = d.Specialty, ProfileImage = d.Image })
                .ToListAsync();
            return Json(new { success = true, doctors });
        }

        [HttpGet]
        public async Task<IActionResult> GetNearbyDoctors(double lat, double lng)
        {
            var doctors = await _context.Doctors.ToListAsync();

            // Haversine distance calculation
            static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
            {
                const double R = 6371;
                var dLat = (lat2 - lat1) * Math.PI / 180;
                var dLon = (lon2 - lon1) * Math.PI / 180;
                var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                        Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) *
                        Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
                return R * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
            }

            var result = doctors.Select(d => new
            {
                d.Id,
                d.Name,
                d.Specialty,
                d.UserId,
                d.Online,
                ProfileImage = d.Image,
                // Compute distance only if doctor has coordinates stored
                distanceKm = (d.Latitude.HasValue && d.Longitude.HasValue)
                    ? (double?)HaversineKm(lat, lng, d.Latitude.Value, d.Longitude.Value)
                    : (double?)null
            })
            .OrderBy(d => d.distanceKm ?? double.MaxValue)
            .ToList();

            return Json(new { success = true, doctors = result });
        }


        public async Task<IActionResult> Wishlist()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "wishlist";
            return View(model);
        }



        public async Task<IActionResult> DoctorProfile(int id)
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "doctors"; // Keep doctors tab active
            
            var doctor = model.AvailableDoctors.FirstOrDefault(d => d.Id == id);
            if (doctor == null)
            {
                return RedirectToAction("Doctors");
            }
            
            model.SelectedDoctor = doctor;

            // Load Reviews explicitly
            await _context.Entry(doctor)
                .Collection(d => d.PatientReviews)
                .LoadAsync();
            
            // Fetch doctor's availability slots
            var availabilitySlots = await _context.DoctorAvailabilitySlots
                .Where(s => s.DoctorId == doctor.UserId && s.IsActive)
                .OrderBy(s => s.DayOfWeek)
                .ThenBy(s => s.StartTime)
                .ToListAsync();
            
            ViewBag.AvailabilitySlots = availabilitySlots;
            
            // Calculate next available slot
            var today = DateTime.Now.DayOfWeek.ToString();
            var currentTime = DateTime.Now.TimeOfDay;
            var nextSlot = availabilitySlots
                .FirstOrDefault(s => s.DayOfWeek == today && s.StartTime > currentTime);
            
            if (nextSlot == null)
            {
                // Find next day's first slot
                var daysOfWeek = new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };
                var todayIndex = Array.IndexOf(daysOfWeek, today);
                for (int i = 1; i <= 7; i++)
                {
                    var nextDay = daysOfWeek[(todayIndex + i) % 7];
                    nextSlot = availabilitySlots.FirstOrDefault(s => s.DayOfWeek == nextDay);
                    if (nextSlot != null) break;
                }
            }
            
            ViewBag.NextAvailableSlot = nextSlot;

            // Pass appointment info for clinic details gate (only active confirmed/scheduled/paid bookings)
            var userId = _userManager.GetUserId(User);
            var latestApptWithDoctor = await _context.Appointments
                .Where(a => a.UserId == userId
                    && a.DoctorId == doctor.Id
                    && (a.Status == "Confirmed" || a.Status == "Scheduled" || a.Status == "Paid"))
                .OrderByDescending(a => a.AppointmentDate)
                .FirstOrDefaultAsync();

            var hasAppointmentWithDoctor = latestApptWithDoctor != null;

            ViewBag.HasAppointmentWithDoctor = hasAppointmentWithDoctor;
            ViewBag.LatestAppointmentId = latestApptWithDoctor?.Id ?? 0;

            // Show toast if redirected here due to denied clinic access
            if (TempData["ClinicAccessDenied"] != null)
            {
                ViewBag.ClinicAccessDeniedFor = TempData["ClinicAccessDenied"]?.ToString();
            }
            
            return View(model);
        }


        public class PushSubscriptionModel
        {
            public string Endpoint { get; set; }
            public string P256dh { get; set; }
            public string Auth { get; set; }
        }

        [HttpPost]
        public async Task<IActionResult> UpdateProfilePicture(IFormFile file)
        {
            if (file == null || file.Length == 0) return Json(new { success = false });

            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Json(new { success = false });

            var imageUrl = await _cloudinaryService.UploadImageAsync(file, "profile_pictures");
            if (string.IsNullOrEmpty(imageUrl)) return Json(new { success = false, message = "Upload failed" });

            user.ProfileImage = imageUrl;
            await _userManager.UpdateAsync(user);

            return Json(new { success = true, imageUrl = user.ProfileImage });
        }

        [HttpPost]
        public async Task<IActionResult> ChangePassword(string currentPassword, string newPassword)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Json(new { success = false });

            var result = await _userManager.ChangePasswordAsync(user, currentPassword, newPassword);
            return Json(new { success = result.Succeeded, errors = result.Errors.Select(e => e.Description) });
        }

        [HttpPost]
        public async Task<IActionResult> RequestSessionRevoke()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Json(new { success = false });

            var code = new Random().Next(100000, 999999).ToString();
            user.VerificationCode = code;
            user.VerificationCodeExpiry = DateTime.UtcNow.AddMinutes(10);
            await _userManager.UpdateAsync(user);

            await _emailSender.SendEmailAsync(user.Email ?? "", "Secure Sign-out Verification", 
                $"Your verification code to sign out other devices is: <b>{code}</b>. This code expires in 10 minutes.");

            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> VerifyAndRevokeSession(string code, string sessionId)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Json(new { success = false, message = "User not found" });

            if (user.VerificationCode != code || user.VerificationCodeExpiry < DateTime.UtcNow)
                return Json(new { success = false, message = "Invalid or expired code" });

            var session = await _context.UserSessions.FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == user.Id);
            if (session == null) return Json(new { success = false, message = "Session not found" });

            session.IsRevoked = true;
            await _context.SaveChangesAsync();

            // Clear code after success
            user.VerificationCode = null;
            await _userManager.UpdateAsync(user);

            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> RevokeAllSessions(string code)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Json(new { success = false });

            if (user.VerificationCode != code || user.VerificationCodeExpiry < DateTime.UtcNow)
                return Json(new { success = false, message = "Invalid or expired code" });

            var currentSessionId = Request.Cookies["MedLink_SessionId"];
            var otherSessions = await _context.UserSessions
                .Where(s => s.UserId == user.Id && s.SessionIdentifier != currentSessionId)
                .ToListAsync();

            foreach (var session in otherSessions)
            {
                session.IsRevoked = true;
            }

            await _context.SaveChangesAsync();
            user.VerificationCode = null;
            await _userManager.UpdateAsync(user);

            return Json(new { success = true });
        }



        private async Task<PatientDashboardModel> GetBaseModelAsync()
        {
            var userId = _userManager.GetUserId(User);
            var user = await _userManager.GetUserAsync(User);
            var userEmail = user?.Email;

            // --- Optimized Parallel Fetching with IDbContextFactory ---
            
            // 1. Appointments
            var appointmentsTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.Appointments
                    .AsNoTracking()
                    .Include(a => a.Doctor)
                    .Where(a => (a.UserId == userId || (a.UserId == null && a.Email == userEmail)) && a.Status == "Confirmed")
                    .OrderByDescending(a => a.AppointmentDate)
                    .Take(25)
                    .ToListAsync();
            });

            // 2. Health Records
            var recordsTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.HealthRecords
                    .AsNoTracking()
                    .Where(r => r.UserId == userId)
                    .OrderByDescending(r => r.Date)
                    .Take(25)
                    .ToListAsync();
            });

            // 3. Medications
            var medicationsTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.Medications
                    .AsNoTracking()
                    .Where(m => m.UserId == userId)
                    .OrderBy(m => m.Name)
                    .ToListAsync();
            });

            // 4. Notifications
            var notificationsTask = _notificationService.GetUserNotificationsAsync(userId);

            // 5. AI Analyses
            var aiAnalysesTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.AIAnalyses
                    .AsNoTracking()
                    .Where(a => a.UserId == userId)
                    .OrderByDescending(a => a.CreatedAt)
                    .Take(20)
                    .ToListAsync();
            });

            // 6. User Sessions
            var sessionsTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.UserSessions
                    .AsNoTracking()
                    .Where(s => s.UserId == userId && !s.IsRevoked)
                    .OrderByDescending(s => s.LastSeen)
                    .Take(10)
                    .Select(s => new UserSession {
                        Id = s.Id,
                        DeviceName = s.DeviceName,
                        IPAddress = s.IPAddress,
                        Location = s.Location,
                        LastSeen = s.LastSeen,
                        SessionIdentifier = s.SessionIdentifier,
                        UserAgent = s.UserAgent
                    }).ToListAsync();
            });

            // 7. Pharmacy Orders
            var ordersTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.PharmacyOrders
                    .AsNoTracking()
                    .Include(o => o.OrderItems)
                    .ThenInclude(oi => oi.Medicine)
                    .Where(o => o.PatientId == userId)
                    .OrderByDescending(o => o.CreatedAt)
                    .Take(10)
                    .ToListAsync();
            });

            // 8. Lab Bookings
            var labBookingsTask = Task.Run(async () => {
                using var context = _contextFactory.CreateDbContext();
                return await context.LabBookings
                    .AsNoTracking()
                    .Include(b => b.Laboratory)
                    .Where(b => b.PatientId == userId)
                    .OrderByDescending(b => b.BookingDate)
                    .Take(10)
                    .ToListAsync();
            });

            await Task.WhenAll(appointmentsTask, recordsTask, medicationsTask, notificationsTask, aiAnalysesTask, sessionsTask, ordersTask, labBookingsTask);

            var model = new PatientDashboardModel
            {
                IsLoading = false,
                PatientName = user?.FirstName ?? User.Identity?.Name?.Split('@')[0] ?? "Alex",
                PatientId = userId,
                PatientEmail = user?.Email,
                Phone = user?.PhoneNumber,
                DateOfBirth = user?.DateOfBirth,
                ProfileImage = user?.ProfileImage ?? "https://picsum.photos/seed/patient/100/100",
                EmailNotificationsEnabled = user?.EmailNotificationsEnabled ?? true,
                PushNotificationsEnabled = user?.PushNotificationsEnabled ?? true,
                MarketingEmailsEnabled = user?.MarketingEmailsEnabled ?? false,
                DarkModeEnabled = user?.DarkModeEnabled ?? false,
                HealthVitals = new List<DashboardVital>
                {
                    new DashboardVital { Label = "Heart Rate", Value = "72", Unit = "bpm", Icon = "heart", Trend = "+2%", Color = "rose" },
                    new DashboardVital { Label = "Temperature", Value = "36.6", Unit = "°C", Icon = "thermometer", Trend = "Stable", Color = "amber" },
                    new DashboardVital { Label = "Blood Oxygen", Value = "98", Unit = "%", Icon = "activity", Trend = "Normal", Color = "emerald" },
                    new DashboardVital { Label = "Daily Steps", Value = "8,432", Unit = "steps", Icon = "zap", Trend = "+12%", Color = "blue" }
                },
                UpcomingConsultations = appointmentsTask.Result.Select(a => new Consultation { 
                    Id = a.Id,
                    DoctorId = a.DoctorId,
                    Doctor = a.Doctor?.Name ?? "General Doctor",
                    Specialty = a.Doctor?.Specialty ?? "General",
                    Time = a.TimeSlot,
                    Type = a.ConsultationType ?? "Video Call",
                    Image = a.Doctor?.Image ?? "https://picsum.photos/seed/doc/100/100",
                    RawDate = a.AppointmentDate,
                    Status = a.Status,
                    SlotDuration = a.Doctor != null && a.Doctor.SlotDuration > 0 ? a.Doctor.SlotDuration : 20
                }).ToList(),
                HealthRecords = recordsTask.Result,
                Medications = medicationsTask.Result,
                Notifications = notificationsTask.Result,
                AIAnalyses = aiAnalysesTask.Result,
                RecentDevices = sessionsTask.Result,
                VapidPublicKey = _configuration["Vapid:PublicKey"],
                BillingHistory = new List<BillingInvoice>(),
                PharmacyOrders = ordersTask.Result,
                LabBookings = labBookingsTask.Result
            };

            // Include seeded doctors (no UserId), approved user-linked doctors, and online doctors.
            // Clone after cache read because UnreadCount is user-specific.
            var cachedDoctors = await _cache.GetOrCreateAsync("ApprovedDoctors:v3", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(3);
                entry.SlidingExpiration = TimeSpan.FromMinutes(1);
                using var context = _contextFactory.CreateDbContext();
                return await (from d in context.Doctors.AsNoTracking()
                             join u in context.Users.AsNoTracking() on d.UserId equals u.Id into userJoin
                             from u in userJoin.DefaultIfEmpty()
                             where !d.IsSuspended && (d.UserId == null || d.Online || (u != null && u.ApprovalStatus != null && u.ApprovalStatus.Contains("Approved")))
                             select d).ToListAsync();
            }) ?? new List<Doctor>();

            model.AvailableDoctors = cachedDoctors.Select(d => new Doctor
            {
                Id = d.Id,
                Name = d.Name,
                Specialty = d.Specialty,
                Rating = d.Rating,
                Reviews = d.Reviews,
                Image = d.Image,
                Availability = d.Availability,
                Online = d.Online,
                Description = d.Description,
                Experience = d.Experience,
                Languages = d.Languages,
                Qualification = d.Qualification,
                Expertise = d.Expertise,
                HospitalAffiliations = d.HospitalAffiliations,
                ClinicAddress = d.ClinicAddress,
                ClinicMapUrl = d.ClinicMapUrl,
                ClinicName = d.ClinicName,
                PmdcRegistrationNumber = d.PmdcRegistrationNumber,
                Latitude = d.Latitude,
                Longitude = d.Longitude,
                UserId = d.UserId,
                SlotDuration = d.SlotDuration,
                BufferTime = d.BufferTime,
                CurrentPlanId = d.CurrentPlanId,
                IsSuspended = d.IsSuspended,
                SuspensionReason = d.SuspensionReason,
                IsAppealing = d.IsAppealing,
                AppealMessage = d.AppealMessage
            }).ToList();
            
            // Temporary Test Doctor for Debugging
            /* Test Debug Doctor Removed */
            
            _logger.LogInformation("Found {Count} approved doctors in the database (including 1 test doctor).", model.AvailableDoctors.Count);

             // Get metadata for sharing/read status
            var latestMessagesList = await _context.ChatMessages
                .AsNoTracking()
                .Where(m => m.SenderId == userId || m.ReceiverId == userId)
                .Where(m => m.DoctorId.HasValue)
                .GroupBy(m => m.DoctorId)
                .Select(g => new { DoctorId = g.Key, MaxTimestamp = g.Max(m => m.Timestamp) })
                .ToListAsync();
            
            var latestMessages = latestMessagesList.ToDictionary(x => x.DoctorId.Value, x => x.MaxTimestamp);

            var unreadCountsList = await _context.ChatMessages
                .AsNoTracking()
                .Where(m => m.ReceiverId == userId && !m.IsRead)
                .Where(m => m.DoctorId.HasValue)
                .GroupBy(m => m.DoctorId)
                .Select(g => new { DoctorId = g.Key, Count = g.Count() })
                .ToListAsync();
            
            var unreadCounts = unreadCountsList.ToDictionary(x => x.DoctorId.Value, x => x.Count);

            var doctorUserMap = await _cache.GetOrCreateAsync("DoctorFeeMap", async entry =>
            {
                entry.SlidingExpiration = TimeSpan.FromMinutes(10);
                return await (from d in _context.Doctors.AsNoTracking()
                             join u in _context.Users.AsNoTracking() on d.UserId equals u.Id
                             select new { d.Id, u.ConsultationFee }).ToDictionaryAsync(x => x.Id, x => x.ConsultationFee);
            });

            model.BillingHistory = appointmentsTask.Result
                .Select(a => {
                    decimal fee = 2000.00m;
                    if (a.DoctorId.HasValue && doctorUserMap.ContainsKey(a.DoctorId.Value)) {
                        fee = doctorUserMap[a.DoctorId.Value];
                    }
                    return new BillingInvoice 
                    { 
                        Id = "INV-" + a.Id.ToString("D5"), 
                        AppointmentId = a.Id,
                        Date = a.AppointmentDate.ToString("MMM dd, yyyy"), 
                        Amount = $"PKR {fee:N2}", 
                        Status = "Paid" 
                    };
                })
                .OrderByDescending(b => b.Date)
                .ToList();

            foreach(var doc in model.AvailableDoctors)
            {
                doc.UnreadCount = unreadCounts.ContainsKey(doc.Id) ? unreadCounts[doc.Id] : 0;
            }

            model.AvailableDoctors = model.AvailableDoctors
                .OrderByDescending(d => latestMessages.ContainsKey(d.Id) ? latestMessages[d.Id] : DateTime.MinValue)
                .ToList();

            /* Support/Admin Logic Removed - Support chat handled separately or disabled */

            // Calculate "IsCurrent" in ViewModel or logic
            var currentSid = Request.Cookies["MedLink_SessionId"];
            foreach(var d in model.RecentDevices) {
                // We'll use a hack to pass "isCurrent" by checking the ID
                if(d.SessionIdentifier == currentSid) {
                    d.Location = "Current Device"; // Using location field as a proxy for UI display tag
                }
            }

            return model;
        }


        [HttpGet]
        public async Task<IActionResult> BookAppointment(int doctorId)
        {
            var doctor = await _context.Doctors.FindAsync(doctorId);
            if (doctor == null) return RedirectToAction("Doctors");

            var user = await _userManager.GetUserAsync(User);
            var model = await GetBaseModelAsync();
            model.SelectedDoctor = doctor;
            
            var doctorUser = await _userManager.FindByIdAsync(doctor.UserId ?? "");
            ViewBag.ConsultationFee = doctorUser?.ConsultationFee ?? 0;
            ViewBag.UserName = user?.FirstName + " " + user?.LastName;
            ViewBag.UserEmail = user?.Email;

            return View(model);
        }

        [HttpPost]
        public async Task<IActionResult> BookAppointment(int doctorId, DateTime date, string timeSlot, string consultType, string notes, string patientName, string email)
        {
            var userId = _userManager.GetUserId(User);
            var doctor = await _context.Doctors.FindAsync(doctorId);
            if (doctor == null) return RedirectToAction("Doctors");

            // Validate that the slot is not already booked
            var cutoff = DateTime.Now.AddMinutes(-30);
            var normSlot = NormalizeTimeSlot(timeSlot);
            var existingAppointments = await _context.Appointments
                .Where(a => a.DoctorId == doctorId &&
                            a.AppointmentDate.Date == date.Date &&
                            a.Status != "Cancelled" && a.Status != "Rejected")
                .ToListAsync();

            var isAlreadyBooked = existingAppointments.Any(a =>
                (a.Status == "Confirmed" || a.Status == "Scheduled" || a.Status == "Paid" || a.Status == "Completed" ||
                 ((a.Status == "Pending" || a.Status == "PendingPayment" || a.Status == "Pending Payment") && a.CreatedAt >= cutoff)) &&
                NormalizeTimeSlot(a.TimeSlot) == normSlot);

            if (isAlreadyBooked)
            {
                TempData["ErrorMessage"] = "This time slot is already booked by another patient. Please choose another time slot.";
                return RedirectToAction("BookAppointment", new { doctorId });
            }

            var appointment = new Appointment
            {
                DoctorId = doctorId,
                AppointmentDate = date,
                TimeSlot = timeSlot,
                ConsultationType = consultType ?? "Video Call",
                Notes = notes ?? "",
                PatientName = patientName,
                Email = email,
                UserId = userId,
                Status = "Pending Payment"
            };

            _context.Appointments.Add(appointment);
            await _context.SaveChangesAsync();

            // Notify Doctor about the new (pending) appointment
            await _notificationService.CreateAndSendNotificationAsync(doctor.UserId, 
                "New Appointment Request", 
                $"{patientName} has requested a {consultType} for {date:MMM dd} at {timeSlot}.", 
                "calendar", "blue");

            // Create Stripe Checkout Session
            var domain = $"{Request.Scheme}://{Request.Host.Value}";
            var options = new SessionCreateOptions
            {
                PaymentMethodTypes = new List<string> { "card" },
                LineItems = new List<SessionLineItemOptions>
                {
                    new SessionLineItemOptions
                    {
                        PriceData = new SessionLineItemPriceDataOptions
                        {
                            UnitAmount = (long)((await _userManager.FindByIdAsync(doctor.UserId ?? ""))?.ConsultationFee * 100 ?? 5500), 
                            Currency = "pkr",
                            ProductData = new SessionLineItemPriceDataProductDataOptions
                            {
                                Name = $"Consultation with {doctor.Name}",
                                Description = $"{consultType} on {date:MMM dd, yyyy} at {timeSlot}",
                            },
                        },
                        Quantity = 1,
                    },
                },
                Mode = "payment",
                SuccessUrl = domain + "/Dashboard/PaymentSuccess?sessionId={CHECKOUT_SESSION_ID}&appointmentId=" + appointment.Id,
                CancelUrl = domain + "/Dashboard/PaymentCancel?appointmentId=" + appointment.Id,
                CustomerEmail = email,
                Metadata = new Dictionary<string, string>
                {
                    { "AppointmentId", appointment.Id.ToString() }
                }
            };

            var service = new SessionService();
            Session session = await service.CreateAsync(options);

            appointment.StripeSessionId = session.Id;
            await _context.SaveChangesAsync();

            return Redirect(session.Url);
        }

        public async Task<IActionResult> PaymentSuccess(string sessionId, int appointmentId)
        {
            var userId = _userManager.GetUserId(User);
            var sessionService = new SessionService();
            var session = await sessionService.GetAsync(sessionId);

            if (session.PaymentStatus == "paid")
            {
                var appointment = await _context.Appointments
                    .Include(a => a.Doctor)
                    .FirstOrDefaultAsync(a => a.Id == appointmentId && a.UserId == userId);

                if (appointment != null && appointment.StripeSessionId == sessionId)
                {
                    appointment.Status = "Confirmed";
                    
                    // Notify User about confirmation
                    await _notificationService.NotifyUserAsync(appointment.UserId, 
                        NotificationType.AppointmentBooked,
                        "Appointment Confirmed", 
                        $"Your appointment with {appointment.Doctor?.Name} on {appointment.AppointmentDate:MMM dd} is now confirmed!",
                        "calendar-check", "emerald");

                    await _context.SaveChangesAsync();
                    
                    // Sync with Admin Ledger (Automated Billing)
                    var adminPatient = await _context.AdminPatients.FirstOrDefaultAsync(p => p.Id == userId);
                    if (adminPatient == null)
                    {
                        var user = await _userManager.FindByIdAsync(userId ?? "");
                        adminPatient = new AdminModels.Patient
                        {
                            Id = userId ?? Guid.NewGuid().ToString(),
                            Name = user?.FullName ?? appointment.PatientName,
                            Diagnostic = "Checkup Referral", // Initial default
                            Status = "STABLE",
                            Node = "Online Portal",
                            DateRegistered = DateTime.Now,
                            Phone = user?.PhoneNumber ?? "",
                            Address = ""
                        };
                        _context.AdminPatients.Add(adminPatient);
                    }

                    var billing = new AdminModels.Billing
                    {
                        PatientId = userId ?? "",
                        Amount = (session.AmountTotal ?? 0) / 100m, // Convert back from cents
                        Description = $"Consultation Fee for appt with Dr. {appointment.Doctor?.Name}",
                        Status = "PAID",
                        DateGenerated = DateTime.Now,
                        InsuranceProvider = null,
                        InsurancePolicyNumber = null
                    };
                    _context.AdminBillings.Add(billing);

                    // --- Credit Doctor Wallet (after platform commission) ---
                    if (appointment.Doctor != null && !string.IsNullOrEmpty(appointment.Doctor.UserId))
                    {
                        var doctorUser = await _userManager.FindByIdAsync(appointment.Doctor.UserId);
                        if (doctorUser != null)
                        {
                            var grossAmount = (session.AmountTotal ?? 0) / 100m;
                            var commissionPct = (await _platformSettings.GetAsync()).ConsultationCommissionPercent;
                            var platformFee = Math.Round(grossAmount * commissionPct / 100m, 2);
                            var netAmount = grossAmount - platformFee;

                            doctorUser.WalletBalance += netAmount;
                            
                            var walletTx = new WalletTransaction
                            {
                                DoctorId = appointment.Doctor.UserId,
                                Amount = grossAmount,
                                PlatformFee = platformFee,
                                NetAmount = netAmount,
                                TransactionType = "EARNING",
                                Description = $"Consultation Earning from {appointment.PatientName} (Platform fee: PKR {platformFee:N2} @ {commissionPct}%)",
                                Status = "Completed",
                                TransactionDate = DateTime.Now,
                                AppointmentId = appointment.Id
                            };
                            _context.WalletTransactions.Add(walletTx);
                        }
                    }

                    await _context.SaveChangesAsync();
                    
                    var model = await GetBaseModelAsync();
                    model.ActiveTab = "appointments";
                    model.SuccessAppointment = appointment;
                    model.AmountPaid = (session.AmountTotal ?? 0) / 100m;
                    return View(model);
                }
            }

            return RedirectToAction("Appointments");
        }

        public async Task<IActionResult> PaymentCancel(int appointmentId)
        {
            var appointment = await _context.Appointments.FindAsync(appointmentId);
            if (appointment != null)
            {
                _context.Appointments.Remove(appointment);
                await _context.SaveChangesAsync();
            }
            return RedirectToAction("Doctors");
        }

        [HttpPost]
        public async Task<IActionResult> CancelAppointment(int id)
        {
            var userId = _userManager.GetUserId(User);
            var appointment = await _context.Appointments
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId);

            if (appointment == null)
            {
                return Json(new { success = false, message = "Appointment not found or unauthorized." });
            }

            // Update status instead of deleting to keep history
            appointment.Status = "Cancelled";
            await _context.SaveChangesAsync();

            // Notify Doctor about cancellation
            if (appointment.DoctorId.HasValue)
            {
                var doctor = await _context.Doctors.FindAsync(appointment.DoctorId.Value);
                if (doctor != null)
                {
                    await _notificationService.CreateAndSendNotificationAsync(doctor.UserId,
                        "Appointment Cancelled",
                        $"Patient {appointment.PatientName} has cancelled their appointment for {appointment.AppointmentDate:MMM dd} at {appointment.TimeSlot}.",
                        "calendar-x", "rose");
                }
            }

            return Json(new { success = true, message = "Appointment cancelled successfully." });
        }

        [HttpGet]
        public async Task<IActionResult> ClinicVisitDetails(int id)
        {
            var userId = _userManager.GetUserId(User);
            var appointment = await _context.Appointments
                .Include(a => a.Doctor)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId);

            if (appointment == null) return RedirectToAction("Consultations");

            // Guard: clinic details only accessible if this appointment is an active confirmed/scheduled/paid booking
            var isConfirmedBooking = appointment.Status == "Confirmed"
                || appointment.Status == "Scheduled"
                || appointment.Status == "Paid";

            if (!isConfirmedBooking)
            {
                TempData["ClinicAccessDenied"] = appointment.Doctor?.Name ?? "this doctor";
                return RedirectToAction("DoctorProfile", new { id = appointment.DoctorId });
            }

            var model = await GetBaseModelAsync();
            model.SelectedDoctor = appointment.Doctor;
            
            ViewBag.Appointment = appointment;
            ViewBag.DoctorUser = await _userManager.FindByIdAsync(appointment.Doctor?.UserId ?? "");

            return View(model);
        }

        // Health Records Actions
        [HttpPost]
        public async Task<IActionResult> UploadHealthRecord(IFormFile file, string category, string provider)
        {
            if (file == null || file.Length == 0)
                return Json(new { success = false, message = "No file selected" });

            var userId = _userManager.GetUserId(User);
            
            var uploadedUrl = await _cloudinaryService.UploadRawFileAsync(file, "health_records");
            if (string.IsNullOrEmpty(uploadedUrl))
                return Json(new { success = false, message = "File upload failed" });

            var fileSizeInMB = (file.Length / 1024.0 / 1024.0).ToString("0.0") + " MB";

            var type = category switch
            {
                "Laboratory" => "Laboratory",
                "Radiology" => "Radiology",
                "Prescription" => "Prescription",
                _ => "Certification"
            };

            var record = new HealthRecord
            {
                UserId = userId,
                Name = Path.GetFileNameWithoutExtension(file.FileName),
                Type = type,
                Category = category,
                Date = DateTime.Now,
                Provider = provider ?? "Self Uploaded",
                FileSize = fileSizeInMB,
                FileType = Path.GetExtension(file.FileName).TrimStart('.').ToUpper(),
                FilePath = uploadedUrl,
                CreatedAt = DateTime.Now
            };

            _context.HealthRecords.Add(record);
            await _context.SaveChangesAsync();

            return Json(new { success = true, message = "File uploaded successfully", record });
        }

        [HttpPost]
        public async Task<IActionResult> SavePrescriptionRecord(int appointmentId, string diagnosis, string medicationsJson)
        {
            try
            {
                var userId = _userManager.GetUserId(User);
                var appointment = await _context.Appointments
                    .Include(a => a.Doctor)
                    .FirstOrDefaultAsync(a => a.Id == appointmentId);

                if (appointment == null) return Json(new { success = false, message = "Appointment not found" });

                // Create HTML Content for the Record
                var htmlContent = $@"
                    <html>
                    <head>
                        <style>
                            body {{ font-family: 'Segoe UI', sans-serif; padding: 40px; color: #333; }}
                            .header {{ border-bottom: 2px solid #eee; padding-bottom: 20px; margin-bottom: 30px; }}
                            .h-title {{ font-size: 24px; font-weight: bold; color: #2563eb; }}
                            .meta {{ display: flex; justify-content: space-between; margin-bottom: 30px; }}
                            .section {{ margin-bottom: 25px; }}
                            .label {{ font-size: 12px; font-weight: bold; text-transform: uppercase; color: #666; display: block; margin-bottom: 5px; }}
                            .value {{ font-size: 16px; background: #f8fafc; padding: 15px; border-radius: 8px; border: 1px solid #e2e8f0; }}
                            .med-item {{ border-bottom: 1px solid #eee; padding: 10px 0; }}
                            .footer {{ margin-top: 50px; font-size: 12px; color: #999; text-align: center; border-top: 1px solid #eee; padding-top: 20px; }}
                        </style>
                    </head>
                    <body>
                        <div class='header'>
                            <div class='h-title'>Digital Prescription</div>
                            <div>MedLink Medical Portal</div>
                        </div>
                        <div class='meta'>
                            <div>
                                <span class='label'>Doctor</span>
                                <strong>Dr. {appointment.Doctor.Name}</strong>
                            </div>
                            <div>
                                <span class='label'>Date</span>
                                <strong>{DateTime.Now:MMM dd, yyyy HH:mm}</strong>
                            </div>
                        </div>
                        <div class='section'>
                            <span class='label'>Clinical Diagnosis</span>
                            <div class='value'>{diagnosis}</div>
                        </div>
                        <div class='section'>
                            <span class='label'>Medications</span>
                            <div class='value'>
                                {medicationsJson}
                            </div>
                        </div>
                        <div class='footer'>
                            This is a digitally generated prescription record from MedLink Portal.
                            Ref: {Guid.NewGuid()}
                        </div>
                    </body>
                    </html>";

                // Save File
                var uploadsPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "prescriptions");
                Directory.CreateDirectory(uploadsPath);
                var fileName = $"RX_{appointmentId}_{DateTime.Now.Ticks}.html";
                var filePath = Path.Combine(uploadsPath, fileName);
                await System.IO.File.WriteAllTextAsync(filePath, htmlContent);

                // Create Health Record
                var record = new HealthRecord
                {
                    UserId = userId,
                    Name = $"Prescription - Dr. {appointment.Doctor.Name}",
                    Type = "Prescription",
                    Category = "Prescription",
                    Date = DateTime.Now,
                    Provider = $"Dr. {appointment.Doctor.Name}",
                    FileSize = "2 KB",
                    FileType = "HTML",
                    FilePath = $"/uploads/prescriptions/{fileName}",
                    CreatedAt = DateTime.Now
                };

                _context.HealthRecords.Add(record);
                await _context.SaveChangesAsync();

                // Notify User about upload
                await _notificationService.NotifyUserAsync(userId,
                    NotificationType.MedicalReportUploaded,
                    "Medical Report Uploaded",
                    $"Your Prescription report from Dr. {appointment.Doctor.Name} has been successfully added to your records.",
                    "file-text", "blue");

                return Json(new { success = true, recordId = record.Id, message = "Prescription saved to records" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        public async Task<IActionResult> DownloadHealthRecord(int id)
        {
            var userId = _userManager.GetUserId(User);
            var record = await _context.HealthRecords
                .FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId);

            if (record == null || string.IsNullOrEmpty(record.FilePath))
                return NotFound();

            var filePath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", record.FilePath.TrimStart('/'));
            
            if (!System.IO.File.Exists(filePath))
                return NotFound();

            var memory = new MemoryStream();
            using (var stream = new FileStream(filePath, FileMode.Open))
            {
                await stream.CopyToAsync(memory);
            }
            memory.Position = 0;

            var contentType = record.FileType.ToLower() switch
            {
                "pdf" => "application/pdf",
                "jpg" or "jpeg" => "image/jpeg",
                "png" => "image/png",
                "dicom" => "application/dicom",
                _ => "application/octet-stream"
            };

            return File(memory, contentType, $"{record.Name}.{record.FileType.ToLower()}");
        }

        [HttpPost]
        public async Task<IActionResult> DeleteHealthRecord(int id)
        {
            var userId = _userManager.GetUserId(User);
            var record = await _context.HealthRecords
                .FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId);

            if (record == null)
                return Json(new { success = false, message = "Record not found" });

            // Delete physical file if exists
            if (!string.IsNullOrEmpty(record.FilePath))
            {
                var filePath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", record.FilePath.TrimStart('/'));
                if (System.IO.File.Exists(filePath))
                {
                    System.IO.File.Delete(filePath);
                }
            }

            _context.HealthRecords.Remove(record);
            await _context.SaveChangesAsync();

            return Json(new { success = true, message = "Record deleted successfully" });
        }

        [HttpPost]
        public async Task<IActionResult> ShareHealthRecord(int recordId, int doctorId)
        {
            var userId = _userManager.GetUserId(User);
            var record = await _context.HealthRecords
                .FirstOrDefaultAsync(r => r.Id == recordId && r.UserId == userId);

            if (record == null)
                return Json(new { success = false, message = "Record not found" });

            var doctor = await _context.Doctors.FindAsync(doctorId);
            if (doctor == null)
                return Json(new { success = false, message = "Doctor not found" });

            // Create chat message with record details
            var message = new ChatMessage
            {
                SenderId = userId,
                ReceiverId = "doctor_" + doctorId,
                DoctorId = doctorId,
                Content = $"📄 Shared Health Record: {record.Name}\n📁 Category: {record.Category}\n📅 Date: {record.Date:MMM dd, yyyy}\n🏥 Provider: {record.Provider}",
                MessageType = "Document",
                AttachmentUrl = record.FilePath,
                AttachmentName = $"{record.Name}.{record.FileType}",
                AttachmentType = record.FileType.ToLower() == "pdf" ? "Document" : "Image",
                Timestamp = DateTime.UtcNow,
                IsRead = false
            };

            _context.ChatMessages.Add(message);
            await _context.SaveChangesAsync();

            return Json(new { success = true, message = $"Record shared with {doctor.Name}" });
        }

        public async Task<IActionResult> DownloadInvoice(int id)
        {
            var userId = _userManager.GetUserId(User);
            var appointment = await _context.Appointments
                .Include(a => a.Doctor)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId);

            if (appointment == null) return NotFound();

            var model = await GetBaseModelAsync();
            model.SuccessAppointment = appointment;
             // Fetch fee
            if (appointment.Doctor != null && !string.IsNullOrEmpty(appointment.Doctor.UserId)) {
                var docUser = await _userManager.FindByIdAsync(appointment.Doctor.UserId);
                model.AmountPaid = docUser?.ConsultationFee ?? 2000;
            } else {
                model.AmountPaid = 2000;
            }
            return View("Invoice", model);
        }
        // Medication Actions
        [HttpPost]
        public async Task<IActionResult> AddMedication(string name, string dosage, string schedule)
        {
            var userId = _userManager.GetUserId(User);
            var medication = new Medication
            {
                Name = name,
                Dosage = dosage,
                Schedule = schedule,
                Taken = false,
                UserId = userId
            };

            _context.Medications.Add(medication);
            await _context.SaveChangesAsync();

            return Json(new { success = true, medication });
        }

        [HttpPost]
        public async Task<IActionResult> ToggleMedication(int id)
        {
            var userId = _userManager.GetUserId(User);
            var med = await _context.Medications.FirstOrDefaultAsync(m => m.Id == id && m.UserId == userId);
            
            if (med != null)
            {
                med.Taken = !med.Taken;
                await _context.SaveChangesAsync();
                return Json(new { success = true, taken = med.Taken });
            }
            
            return Json(new { success = false });
        }



        [HttpGet]
        [HttpPost]
        public async Task<IActionResult> TranslateTranscription(string text, int appointmentId = 0, string speakerRole = "")
        {
            if (string.IsNullOrEmpty(text)) return Json(new { success = false });
            
            var userId = _userManager.GetUserId(User);
            var userName = User.Identity?.Name?.Split('@')[0] ?? "User";

            var (englishText, urduText, detectedLang) = await _aiChatService.TranslateMedicalSpeechAsync(text);

            // Save to database if appointmentId is provided
            if (appointmentId > 0 && !string.IsNullOrEmpty(speakerRole))
            {
                try
                {
                    var transcript = new ConsultationTranscript
                    {
                        AppointmentId = appointmentId,
                        SpeakerId = userId,
                        SpeakerName = userName,
                        SpeakerRole = speakerRole,
                        OriginalText = text,
                        EnglishTranslation = englishText,
                        UrduTranslation = urduText,
                        DetectedLanguage = detectedLang,
                        Timestamp = DateTime.UtcNow
                    };
                    
                    _context.ConsultationTranscripts.Add(transcript);
                    await _context.SaveChangesAsync();
                }
                catch (Exception ex)
                {
                    // Log error but don't fail the request
                    Console.WriteLine($"Error saving transcript: {ex.Message}");
                }
            }
            
            return Json(new { 
                success = true, 
                original = text,
                english = englishText,
                urdu = urduText,
                detectedLanguage = detectedLang
            });
        }

        [HttpPost]
        [RequestSizeLimit(50 * 1024 * 1024)]
        public async Task<IActionResult> UploadConsultationAudio(IFormFile audio, int appointmentId = 0, string speakerRole = "Doctor")
        {
            if (audio == null || audio.Length == 0)
                return Json(new { success = false, message = "No audio recorded." });

            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId)) return Unauthorized();
            var userName = User.Identity?.Name?.Split('@')[0] ?? "User";

            try
            {
                byte[] audioBytes;
                using (var ms = new MemoryStream())
                {
                    await audio.CopyToAsync(ms);
                    audioBytes = ms.ToArray();
                }

                // 1. Archive full consultation audio on Cloudinary
                var audioUrl = await _cloudinaryService.UploadRawFileAsync(audio, "consultation_audio");

                // 2. Transcribe with Groq Whisper + translate to EN/UR
                var (transcript, englishText, urduText, detectedLang) =
                    await _aiChatService.TranscribeAndTranslateAudioAsync(audioBytes, audio.FileName);

                if (string.IsNullOrWhiteSpace(transcript))
                {
                    return Json(new { success = true, audioUrl, transcript = "", message = "Audio archived; no speech detected." });
                }

                if (appointmentId > 0)
                {
                    _context.ConsultationTranscripts.Add(new ConsultationTranscript
                    {
                        AppointmentId = appointmentId,
                        SpeakerId = userId,
                        SpeakerName = userName,
                        SpeakerRole = string.IsNullOrWhiteSpace(speakerRole) ? "Consultation" : speakerRole,
                        OriginalText = transcript,
                        EnglishTranslation = englishText,
                        UrduTranslation = urduText,
                        DetectedLanguage = detectedLang,
                        Timestamp = DateTime.UtcNow
                    });
                    await _context.SaveChangesAsync();
                }

                return Json(new
                {
                    success = true,
                    audioUrl,
                    transcript,
                    english = englishText,
                    urdu = urduText,
                    detectedLanguage = detectedLang
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> TranscriptionHistory()
        {
            // Self-healing: Ensure ConsultationTranscripts table exists
            try {
                await _context.Database.ExecuteSqlRawAsync(@"
                    IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[ConsultationTranscripts]') AND type in (N'U'))
                    BEGIN
                        CREATE TABLE [ConsultationTranscripts] (
                            [Id] int NOT NULL IDENTITY,
                            [AppointmentId] int NOT NULL,
                            [SpeakerId] nvarchar(max) NOT NULL,
                            [SpeakerName] nvarchar(100) NOT NULL,
                            [SpeakerRole] nvarchar(20) NOT NULL,
                            [OriginalText] nvarchar(max) NOT NULL,
                            [EnglishTranslation] nvarchar(max) NOT NULL,
                            [UrduTranslation] nvarchar(max) NOT NULL,
                            [DetectedLanguage] nvarchar(50) NOT NULL,
                            [Timestamp] datetime2 NOT NULL,
                            CONSTRAINT [PK_ConsultationTranscripts] PRIMARY KEY ([Id]),
                            CONSTRAINT [FK_ConsultationTranscripts_Appointments_AppointmentId] FOREIGN KEY ([AppointmentId]) REFERENCES [Appointments] ([Id]) ON DELETE CASCADE
                        );
                        CREATE INDEX [IX_ConsultationTranscripts_AppointmentId] ON [ConsultationTranscripts] ([AppointmentId]);
                    END
                ");
            } catch { /* Ignore if it exists or fails silently */ }

            var model = await GetBaseModelAsync();
            model.ActiveTab = "transcription-history";

            // Filter consultations to only those that have transcripts
            var consultationIdsWithTranscripts = await _context.ConsultationTranscripts
                .Select(t => t.AppointmentId)
                .Distinct()
                .ToListAsync();

            model.UpcomingConsultations = model.UpcomingConsultations
                .Where(c => consultationIdsWithTranscripts.Contains(c.Id))
                .OrderByDescending(c => c.RawDate)
                .ToList();

            ViewData["HeaderTitle"] = "Transcription History";
            ViewData["HeaderSubtitle"] = "Review your past consultation transcripts and AI insights.";

            return View(model);
        }

        [HttpGet]
        public async Task<IActionResult> SecurityProtocol()
        {
            var model = await GetBaseModelAsync();
            model.ActiveTab = "transcription-history";
            
            ViewData["HeaderTitle"] = "Security Protocol";
            ViewData["HeaderSubtitle"] = "Understanding MedLink's military-grade data protection architecture.";
            
            return View(model);
        }


        public async Task<IActionResult> TranscriptHistory(int id)
        {
            // Self-healing: Ensure ConsultationTranscripts table exists
            try {
                await _context.Database.ExecuteSqlRawAsync(@"
                    IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[ConsultationTranscripts]') AND type in (N'U'))
                    BEGIN
                        CREATE TABLE [ConsultationTranscripts] (
                            [Id] int NOT NULL IDENTITY,
                            [AppointmentId] int NOT NULL,
                            [SpeakerId] nvarchar(max) NOT NULL,
                            [SpeakerName] nvarchar(100) NOT NULL,
                            [SpeakerRole] nvarchar(20) NOT NULL,
                            [OriginalText] nvarchar(max) NOT NULL,
                            [EnglishTranslation] nvarchar(max) NOT NULL,
                            [UrduTranslation] nvarchar(max) NOT NULL,
                            [DetectedLanguage] nvarchar(50) NOT NULL,
                            [Timestamp] datetime2 NOT NULL,
                            CONSTRAINT [PK_ConsultationTranscripts] PRIMARY KEY ([Id]),
                            CONSTRAINT [FK_ConsultationTranscripts_Appointments_AppointmentId] FOREIGN KEY ([AppointmentId]) REFERENCES [Appointments] ([Id]) ON DELETE CASCADE
                        );
                        CREATE INDEX [IX_ConsultationTranscripts_AppointmentId] ON [ConsultationTranscripts] ([AppointmentId]);
                    END
                ");
            } catch { /* Ignore */ }

            var userId = _userManager.GetUserId(User);
            var appointment = await _context.Appointments
                .Include(a => a.Doctor)
                .FirstOrDefaultAsync(a => a.Id == id);

            if (appointment == null) return NotFound();

            bool isPatient = appointment.UserId == userId;
            bool isDoctor = appointment.Doctor != null && appointment.Doctor.UserId == userId;
            if (!isPatient && !isDoctor) return Unauthorized();

            ViewBag.AppointmentId = id;
            ViewBag.DoctorName = appointment.Doctor?.Name ?? "Doctor";
            ViewBag.PatientName = (await _context.Users.FindAsync(appointment.UserId))?.Name ?? "Patient";
            ViewBag.AppointmentDate = appointment.AppointmentDate.ToString("MMMM dd, yyyy");

            var model = await GetBaseModelAsync();
            model.ActiveTab = "transcription-history";
            ViewData["HeaderTitle"] = "Consultation Transcript";
            ViewData["HeaderSubtitle"] = $"Session with Dr. {ViewBag.DoctorName} on {ViewBag.AppointmentDate}";
            return View(model);
        }

        public async Task<IActionResult> ConsultationRoom(string id)
        {
            var userId = _userManager.GetUserId(User);

            if (!string.IsNullOrEmpty(id) && id.StartsWith("triage_"))
            {
                var doctorUserId = Request.Query["doctorUserId"].ToString();
                var doctorIdStr = Request.Query["doctorId"].ToString();
                Doctor doctor = null;
                if (!string.IsNullOrEmpty(doctorUserId))
                    doctor = await _context.Doctors.FirstOrDefaultAsync(d => d.UserId == doctorUserId);
                else if (int.TryParse(doctorIdStr, out int docId))
                    doctor = await _context.Doctors.FirstOrDefaultAsync(d => d.Id == docId);
                if (doctor == null)
                    doctor = await _context.Doctors.FirstOrDefaultAsync();

                ViewBag.AppointmentId = id;
                ViewBag.DoctorName    = doctor?.Name  ?? "Doctor";
                ViewBag.DoctorImage   = doctor?.Image ?? "https://picsum.photos/seed/doc/100/100";
                ViewBag.PatientName   = User.Identity?.Name?.Split('@')[0] ?? "Patient";
                ViewBag.PatientUserId = userId;
                ViewBag.DoctorUserId  = doctor?.UserId ?? "";
                ViewBag.CurrentUserId = userId;
                ViewBag.IsPrescriptionLocked = false;
                ViewBag.PrescriptionData     = null;
                var mt = await GetBaseModelAsync(); mt.ActiveTab = "appointments";
                return View(mt);
            }

            if (!int.TryParse(id, out int appointmentId)) return NotFound();
            var appt = await _context.Appointments
                .Include(a => a.Doctor)
                .FirstOrDefaultAsync(a => a.Id == appointmentId);
            if (appt == null) return NotFound();
            var patientUser = await _context.Users.FindAsync(appt.UserId);
            bool ip = appt.UserId == userId;
            bool id2 = appt.Doctor != null && appt.Doctor.UserId == userId;
            if (!ip && !id2) return Unauthorized();

            ViewBag.AppointmentId        = id;
            ViewBag.DoctorName           = appt.Doctor?.Name  ?? "Doctor";
            ViewBag.DoctorImage          = appt.Doctor?.Image ?? "https://picsum.photos/seed/doc/100/100";
            ViewBag.PatientName          = patientUser?.Name ?? patientUser?.UserName ?? "Patient";
            ViewBag.PatientUserId        = appt.UserId;
            ViewBag.DoctorUserId         = appt.Doctor?.UserId;
            ViewBag.CurrentUserId        = userId;
            ViewBag.IsPrescriptionLocked = false;
            ViewBag.PrescriptionData     = null;
            var mr = await GetBaseModelAsync(); mr.ActiveTab = "appointments";
            return View(mr);
        }

        [HttpPost]
        public async Task<IActionResult> UploadConsultationFile(IFormFile file)
        {
            if (file == null || file.Length == 0)
                return Json(new { success = false, message = "No file uploaded" });
            try
            {
                var url = file.ContentType.StartsWith("image/")
                    ? await _cloudinaryService.UploadImageAsync(file, "consultation_files")
                    : await _cloudinaryService.UploadRawFileAsync(file, "consultation_files");
                var type = file.ContentType.StartsWith("image/") ? "image" : "file";
                return Json(new { success = true, url, type, name = file.FileName });
            }
            catch (Exception ex) { return Json(new { success = false, message = ex.Message }); }
        }

        [HttpPost]
        public async Task<IActionResult> UpdateSettings(string fullName, string phone, string dob, bool emailNotifications, bool pushNotifications)
        {
            var userId = _userManager.GetUserId(User);
            var user   = await _userManager.FindByIdAsync(userId ?? "");
            if (user == null) return Json(new { success = false, message = "User not found" });
            if (!string.IsNullOrEmpty(fullName))
            {
                var parts = fullName.Trim().Split(' ', 2);
                user.FirstName = parts[0];
                user.LastName  = parts.Length > 1 ? parts[1] : "";
            }
            user.PhoneNumber = phone;
            if (DateTime.TryParse(dob, out var date)) user.DateOfBirth = date;
            user.EmailNotificationsEnabled = emailNotifications;
            user.PushNotificationsEnabled  = pushNotifications;
            var result = await _userManager.UpdateAsync(user);
            return Json(new { success = result.Succeeded, message = result.Succeeded ? "Settings updated" : "Update failed" });
        }

        [HttpPost]
        public async Task<IActionResult> SubscribeToPush([FromBody] Models.PushSubscriptionViewModel model)
        {
            var userId = _userManager.GetUserId(User);
            if (userId == null) return Unauthorized();
            if (model.Endpoint == "RESET_TRIGGER")
            {
                var subs = await _context.PushSubscriptions.Where(s => s.UserId == userId).ToListAsync();
                _context.PushSubscriptions.RemoveRange(subs);
                await _context.SaveChangesAsync();
                return Json(new { success = true });
            }
            var existing = await _context.PushSubscriptions.FirstOrDefaultAsync(s => s.Endpoint == model.Endpoint);
            if (existing != null) _context.PushSubscriptions.Remove(existing);
            var sub = new PushSubscription
            {
                UserId    = userId,
                Endpoint  = model.Endpoint,
                P256dh    = model.P256dh,
                Auth      = model.Auth,
                CreatedAt = DateTime.Now
            };
            _context.PushSubscriptions.Add(sub);
            await _context.SaveChangesAsync();
            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> MarkNotificationAsRead(int id)
        {
            await _notificationService.MarkAsReadAsync(id);
            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> MarkAllNotificationsAsRead()
        {
            var userId = _userManager.GetUserId(User);
            if (userId != null)
            {
                await _notificationService.MarkAllAsReadAsync(userId);
            }
            return Json(new { success = true });
        }

        private static string NormalizeTimeSlot(string? slot)
        {
            if (string.IsNullOrWhiteSpace(slot)) return string.Empty;
            var trimmed = slot.Trim();
            if (DateTime.TryParse(trimmed, out var dt))
            {
                return dt.ToString("hh:mm tt");
            }
            if (TimeSpan.TryParse(trimmed, out var ts))
            {
                return DateTime.Today.Add(ts).ToString("hh:mm tt");
            }
            return trimmed.ToUpperInvariant();
        }
    }

    public class AiDoctorChatRequest
    {
        public string? Message { get; set; }
    }
}
