using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MedLinkPortal.Models;

namespace MedLinkPortal.Services
{
    public class TriageEscalationService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly TimeSpan _interval = TimeSpan.FromSeconds(15);

        public TriageEscalationService(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ProcessEscalationsAsync();
                    await ProcessNoDoctorAvailableAsync();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[TriageEscalation] Error: {ex.Message}");
                }

                await Task.Delay(_interval, stoppingToken);
            }
        }

        /// <summary>
        /// For every Pending request where the assigned doctor hasn't responded within 60s,
        /// escalate to the next available online doctor, or mark NoDoctorAvailable.
        /// </summary>
        private async Task ProcessEscalationsAsync()
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var notificationService = scope.ServiceProvider.GetRequiredService<INotificationService>();

            var now = DateTime.UtcNow;

            var expiredRequests = await context.TriageRequests
                .Where(t => (t.Status == TriageStatus.Pending || t.Status == TriageStatus.Escalated)
                         && t.DoctorResponseDeadline != null
                         && t.DoctorResponseDeadline < now)
                .ToListAsync();

            const int maxEscalations = 5;

            foreach (var request in expiredRequests)
            {
                var triedIds = JsonSerializer.Deserialize<List<int>>(request.TriedDoctorIds) ?? new List<int>();

                // Add currently assigned doctor to tried list
                if (request.AssignedDoctorId.HasValue && !triedIds.Contains(request.AssignedDoctorId.Value))
                    triedIds.Add(request.AssignedDoctorId.Value);

                Doctor? nextDoctor = null;
                if (request.EscalationCount < maxEscalations)
                {
                    // Try specialty match first, then any online doctor not yet tried
                    nextDoctor = await context.Doctors
                        .Where(d => d.Online
                                 && !triedIds.Contains(d.Id)
                                 && d.Specialty.ToLower() == request.Specialty.ToLower())
                        .FirstOrDefaultAsync();

                    if (nextDoctor == null)
                        nextDoctor = await context.Doctors
                            .Where(d => d.Online && !triedIds.Contains(d.Id))
                            .FirstOrDefaultAsync();
                }

                if (nextDoctor != null)
                {
                    request.AssignedDoctorId = nextDoctor.Id;
                    request.AssignedDoctorUserId = nextDoctor.UserId;
                    request.DoctorResponseDeadline = DateTime.UtcNow.AddSeconds(60);
                    request.TriedDoctorIds = JsonSerializer.Serialize(triedIds);
                    request.EscalationCount++;
                    request.Status = TriageStatus.Escalated;

                    // Notify next doctor
                    if (!string.IsNullOrEmpty(nextDoctor.UserId))
                    {
                        await notificationService.NotifyUserAsync(
                            nextDoctor.UserId,
                            NotificationType.TriageRequestReceived,
                            "🚨 Urgent Triage Request",
                            $"Patient needs immediate attention. Symptoms: {request.Symptoms}. Priority: {request.Priority}. You have 60 seconds to accept.",
                            "alert-triangle",
                            "red",
                            new Dictionary<string, string>
                            {
                                { "type", "triage_request" },
                                { "sessionId", request.SessionId },
                                { "priority", request.Priority },
                                { "specialty", request.Specialty }
                            }
                        );
                    }

                    // Notify patient of escalation
                    await notificationService.NotifyUserAsync(
                        request.PatientUserId,
                        NotificationType.General,
                        "Connecting to another doctor...",
                        $"Your previous doctor was unavailable. Connecting you to another {request.Specialty} specialist.",
                        "refresh-cw",
                        "blue"
                    );
                }
                else
                {
                    request.Status = TriageStatus.NoDoctorAvailable;
                    request.DoctorResponseDeadline = null;
                    request.TriedDoctorIds = JsonSerializer.Serialize(triedIds);

                    await notificationService.NotifyUserAsync(
                        request.PatientUserId,
                        NotificationType.TriageNoDoctorAvailable,
                        "No Doctor Available Right Now",
                        "All doctors are currently offline. We will notify you as soon as a doctor comes online.",
                        "wifi-off",
                        "orange"
                    );
                }

                await context.SaveChangesAsync();
            }
        }

        /// <summary>
        /// For NoDoctorAvailable requests (within last 15 minutes where patient opted into Notify Me),
        /// check if a matching doctor just came online and re-queue them once.
        /// </summary>
        private async Task ProcessNoDoctorAvailableAsync()
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var notificationService = scope.ServiceProvider.GetRequiredService<INotificationService>();

            var waitingRequests = await context.TriageRequests
                .Where(t => t.Status == TriageStatus.NoDoctorAvailable
                         && t.NotifyWhenOnline
                         && t.CreatedAt > DateTime.UtcNow.AddMinutes(-15))
                .ToListAsync();

            foreach (var request in waitingRequests)
            {
                var triedIds = JsonSerializer.Deserialize<List<int>>(request.TriedDoctorIds) ?? new List<int>();

                var availableDoctor = await context.Doctors
                    .Where(d => d.Online
                             && !triedIds.Contains(d.Id)
                             && d.Specialty.ToLower() == request.Specialty.ToLower())
                    .FirstOrDefaultAsync();

                if (availableDoctor == null)
                    availableDoctor = await context.Doctors
                        .Where(d => d.Online && !triedIds.Contains(d.Id))
                        .FirstOrDefaultAsync();

                if (availableDoctor != null)
                {
                    request.AssignedDoctorId = availableDoctor.Id;
                    request.AssignedDoctorUserId = availableDoctor.UserId;
                    request.DoctorResponseDeadline = DateTime.UtcNow.AddSeconds(60);
                    request.Status = TriageStatus.Pending;
                    request.NotifyWhenOnline = false;

                    // Notify patient that a doctor is now online
                    await notificationService.NotifyUserAsync(
                        request.PatientUserId,
                        NotificationType.TriageDoctorOnline,
                        "🟢 Doctor Now Available!",
                        $"A {request.Specialty} specialist is now online. Tap to start your triage consultation.",
                        "user-check",
                        "green",
                        new Dictionary<string, string>
                        {
                            { "type", "triage_doctor_online" },
                            { "sessionId", request.SessionId }
                        }
                    );

                    // Notify the doctor
                    if (!string.IsNullOrEmpty(availableDoctor.UserId))
                    {
                        await notificationService.NotifyUserAsync(
                            availableDoctor.UserId,
                            NotificationType.TriageRequestReceived,
                            "🚨 Waiting Triage Patient",
                            $"A patient has been waiting for a {request.Specialty} consultation. Symptoms: {request.Symptoms}.",
                            "alert-triangle",
                            "red",
                            new Dictionary<string, string>
                            {
                                { "type", "triage_request" },
                                { "sessionId", request.SessionId },
                                { "priority", request.Priority },
                                { "specialty", request.Specialty }
                            }
                        );
                    }

                    await context.SaveChangesAsync();
                }
            }
        }
    }
}
