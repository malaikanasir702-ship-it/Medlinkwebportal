using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MedLinkPortal.Areas.Admin.Models;
using MedLinkPortal.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class TriageAdminController : Controller
    {
        private readonly ApplicationDbContext _context;

        public TriageAdminController(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<IActionResult> Index(string? status = null, string? search = null)
        {
            var requests = await _context.TriageRequests
                .Include(t => t.Patient)
                .Include(t => t.Session)
                .OrderByDescending(t => t.CreatedAt)
                .Take(500)
                .ToListAsync();

            var doctorIds = requests
                .Where(r => r.AssignedDoctorId.HasValue)
                .Select(r => r.AssignedDoctorId!.Value)
                .Distinct()
                .ToList();

            var doctorUserIds = requests
                .Select(r => r.Session?.DoctorUserId ?? r.AssignedDoctorUserId)
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct()
                .ToList();

            var doctors = await _context.Doctors
                .Where(d => doctorIds.Contains(d.Id) || (d.UserId != null && doctorUserIds.Contains(d.UserId)))
                .Select(d => new { d.Id, d.UserId, d.Name, d.Specialty })
                .ToListAsync();

            var doctorById = doctors.ToDictionary(d => d.Id, d => d);
            var doctorByUserId = doctors
                .Where(d => !string.IsNullOrEmpty(d.UserId))
                .GroupBy(d => d.UserId!)
                .ToDictionary(g => g.Key, g => g.First());

            var now = DateTime.UtcNow;
            var viewModels = requests.Select(r =>
            {
                var docUserId = r.Session?.DoctorUserId ?? r.AssignedDoctorUserId;
                var doc = (!string.IsNullOrEmpty(docUserId) && doctorByUserId.TryGetValue(docUserId, out var dByU))
                    ? dByU
                    : (r.AssignedDoctorId.HasValue && doctorById.TryGetValue(r.AssignedDoctorId.Value, out var dByI) ? dByI : null);

                int? durationMins = null;
                string durationDisplay = "—";
                bool isOngoing = false;

                if (r.Session != null)
                {
                    var mins = r.Session.DurationMinutes;
                    if (mins <= 0 && r.Session.EndedAt.HasValue)
                    {
                        var secs = (int)Math.Max(0, (r.Session.EndedAt.Value - r.Session.StartedAt).TotalSeconds);
                        durationMins = 0;
                        durationDisplay = secs < 60 ? $"{secs} sec" : $"{secs / 60} min";
                    }
                    else
                    {
                        durationMins = mins;
                        durationDisplay = $"{mins} min";
                    }
                }
                else if (r.Status == TriageStatus.DoctorAssigned && r.AssignedAt.HasValue)
                {
                    var elapsed = Math.Max(0, (int)(now - r.AssignedAt.Value).TotalMinutes);
                    durationMins = elapsed;
                    durationDisplay = $"Ongoing ({elapsed} min)";
                    isOngoing = true;
                }
                else if (r.CompletedAt.HasValue && r.AssignedAt.HasValue)
                {
                    var mins = Math.Max(0, (int)Math.Round((r.CompletedAt.Value - r.AssignedAt.Value).TotalMinutes));
                    durationMins = mins;
                    durationDisplay = $"{mins} min";
                }

                var patientName = !string.IsNullOrWhiteSpace(r.Patient?.FullName)
                    ? r.Patient.FullName
                    : (r.Patient?.Email ?? r.PatientUserId);

                return new TriageRequestAdminViewModel
                {
                    Id = r.Id,
                    SessionId = r.SessionId,
                    PatientUserId = r.PatientUserId,
                    PatientName = patientName,
                    PatientEmail = r.Patient?.Email ?? string.Empty,
                    AssignedDoctorId = r.AssignedDoctorId,
                    AssignedDoctorUserId = docUserId,
                    DoctorName = doc != null ? $"Dr. {doc.Name}" : "Unassigned",
                    DoctorSpecialty = doc?.Specialty ?? r.Specialty,
                    Symptoms = r.Symptoms,
                    SymptomDuration = r.Duration,
                    Intensity = r.Intensity,
                    Priority = r.Priority,
                    Specialty = r.Specialty,
                    Status = r.Status,
                    EscalationCount = r.EscalationCount,
                    CreatedAt = r.CreatedAt,
                    AssignedAt = r.AssignedAt,
                    CompletedAt = r.CompletedAt,
                    SessionStartedAt = r.Session?.StartedAt ?? r.AssignedAt,
                    SessionEndedAt = r.Session?.EndedAt ?? r.CompletedAt,
                    DurationMinutes = durationMins,
                    DurationDisplay = durationDisplay,
                    IsOngoing = isOngoing,
                    RevenueAmount = r.Session?.TotalRevenue ?? r.RevenueAmount,
                    HasSession = r.Session != null
                };
            }).ToList();

            ViewBag.AllTotal = viewModels.Count;
            ViewBag.AllPending = viewModels.Count(r => r.Status == TriageStatus.Pending || r.Status == TriageStatus.Escalated);
            ViewBag.AllAssigned = viewModels.Count(r => r.Status == TriageStatus.DoctorAssigned);
            ViewBag.AllCompleted = viewModels.Count(r => r.Status == TriageStatus.Completed);
            ViewBag.AllNoDoctor = viewModels.Count(r => r.Status == TriageStatus.NoDoctorAvailable);
            ViewBag.TotalRevenue = viewModels.Sum(r => r.RevenueAmount);
            var completedDurations = viewModels
                .Where(r => r.Status == TriageStatus.Completed && r.DurationMinutes.HasValue)
                .Select(r => r.DurationMinutes!.Value)
                .ToList();
            ViewBag.AvgDurationMinutes = completedDurations.Any()
                ? Math.Round(completedDurations.Average(), 1)
                : 0;

            if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<TriageStatus>(status, true, out var parsedStatus))
            {
                viewModels = viewModels.Where(v => v.Status == parsedStatus).ToList();
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var q = search.Trim().ToLowerInvariant();
                viewModels = viewModels.Where(v =>
                    v.PatientName.ToLowerInvariant().Contains(q) ||
                    v.PatientEmail.ToLowerInvariant().Contains(q) ||
                    v.DoctorName.ToLowerInvariant().Contains(q) ||
                    v.Symptoms.ToLowerInvariant().Contains(q) ||
                    v.SessionId.ToLowerInvariant().Contains(q)
                ).ToList();
            }

            ViewBag.SelectedStatus = status ?? "";
            ViewBag.SearchQuery = search ?? "";

            return View(viewModels);
        }

        public async Task<IActionResult> Sessions()
        {
            var sessions = await _context.TriageSessions
                .Include(s => s.TriageRequest)
                .ThenInclude(r => r!.Patient)
                .OrderByDescending(s => s.CreatedAt)
                .Take(500)
                .ToListAsync();

            var doctorUserIds = sessions
                .Select(s => s.DoctorUserId)
                .Where(id => !string.IsNullOrEmpty(id))
                .Distinct()
                .ToList();

            var patientUserIds = sessions
                .Where(s => s.TriageRequest?.Patient == null && !string.IsNullOrEmpty(s.PatientUserId))
                .Select(s => s.PatientUserId)
                .Distinct()
                .ToList();

            var doctors = await _context.Doctors
                .Where(d => d.UserId != null && doctorUserIds.Contains(d.UserId))
                .Select(d => new { d.UserId, d.Name, d.Specialty })
                .ToListAsync();

            var doctorByUserId = doctors
                .Where(d => !string.IsNullOrEmpty(d.UserId))
                .GroupBy(d => d.UserId!)
                .ToDictionary(g => g.Key, g => g.First());

            var extraPatients = patientUserIds.Any()
                ? await _context.Users
                    .Where(u => patientUserIds.Contains(u.Id))
                    .ToDictionaryAsync(u => u.Id, u => (FullName: u.FullName, Email: u.Email))
                : new Dictionary<string, (string? FullName, string? Email)>();

            var viewModels = sessions.Select(s =>
            {
                doctorByUserId.TryGetValue(s.DoctorUserId, out var doc);

                string patientName = s.TriageRequest?.Patient?.FullName ?? string.Empty;
                string patientEmail = s.TriageRequest?.Patient?.Email ?? string.Empty;

                if (string.IsNullOrWhiteSpace(patientName) && extraPatients.TryGetValue(s.PatientUserId, out var p))
                {
                    patientName = p.FullName ?? p.Email ?? s.PatientUserId;
                    patientEmail = p.Email ?? string.Empty;
                }
                if (string.IsNullOrWhiteSpace(patientName))
                {
                    patientName = !string.IsNullOrWhiteSpace(patientEmail) ? patientEmail : s.PatientUserId;
                }

                string durationDisplay;
                if (s.DurationMinutes <= 0 && s.EndedAt.HasValue)
                {
                    var secs = (int)Math.Max(0, (s.EndedAt.Value - s.StartedAt).TotalSeconds);
                    durationDisplay = secs < 60 ? $"{secs} sec" : $"{secs / 60} min";
                }
                else
                {
                    durationDisplay = $"{s.DurationMinutes} min";
                }

                return new TriageSessionAdminViewModel
                {
                    Id = s.Id,
                    SessionId = s.TriageRequest?.SessionId ?? $"#{s.Id}",
                    PatientName = patientName,
                    PatientEmail = patientEmail,
                    DoctorName = doc != null ? $"Dr. {doc.Name}" : s.DoctorUserId,
                    DoctorSpecialty = doc?.Specialty ?? s.TriageRequest?.Specialty ?? string.Empty,
                    Symptoms = s.TriageRequest?.Symptoms ?? string.Empty,
                    Priority = s.TriageRequest?.Priority ?? string.Empty,
                    StartedAt = s.StartedAt,
                    EndedAt = s.EndedAt,
                    DurationMinutes = s.DurationMinutes,
                    DurationDisplay = durationDisplay,
                    TotalRevenue = s.TotalRevenue,
                    DoctorShare = s.DoctorShare,
                    PlatformShare = s.PlatformShare,
                    DoctorPaid = s.DoctorPaid,
                    CreatedAt = s.CreatedAt
                };
            }).ToList();

            return View(viewModels);
        }
    }
}
