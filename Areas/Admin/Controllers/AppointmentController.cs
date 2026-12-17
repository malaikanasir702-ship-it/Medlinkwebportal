using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MedLinkPortal.Areas.Identity.Pages.Account;
using MedLinkPortal.Models;
using MedLinkPortal.Services;
using Appointment = MedLinkPortal.Areas.Admin.Models.Appointment;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace MedLinkPortal.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class AppointmentController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IAdminGovernanceService _governance;
        private readonly INotificationService _notificationService;

        public AppointmentController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            IAdminGovernanceService governance,
            INotificationService notificationService)
        {
            _context = context;
            _userManager = userManager;
            _governance = governance;
            _notificationService = notificationService;
        }

        public async Task<IActionResult> Index()
        {
            var appointments = await _context.AdminAppointments
                .Include(a => a.Patient)
                .Include(a => a.Physician)
                .ToListAsync();
            // For the dropdowns in the create/edit modals
            ViewBag.Patients = await _context.AdminPatients.ToListAsync();
            ViewBag.Physicians = await _context.AdminPhysicians.ToListAsync();

            var liveAppointments = await _context.Appointments
                .Include(a => a.Doctor)
                .Include(a => a.Patient)
                .OrderByDescending(a => a.AppointmentDate)
                .Take(100)
                .ToListAsync();

            var activeDoctors = await _context.Doctors
                .Where(d => !d.IsSuspended)
                .OrderBy(d => d.Name)
                .ToListAsync();

            ViewBag.LiveAppointments = liveAppointments;
            ViewBag.ActiveDoctors = activeDoctors;
            return View(appointments);
        }

        [HttpPost]
        public async Task<IActionResult> CancelWithRefund(int id, string? reason)
        {
            var appt = await _context.Appointments
                .Include(a => a.Doctor)
                .FirstOrDefaultAsync(a => a.Id == id);
            if (appt == null) return Json(new { success = false, message = "Appointment not found." });
            if (appt.Status == "Cancelled") return Json(new { success = false, message = "Appointment is already cancelled." });

            appt.Status = "Cancelled";
            var hasPayment = !string.IsNullOrEmpty(appt.StripeSessionId);
            await _context.SaveChangesAsync();

            if (!string.IsNullOrEmpty(appt.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    appt.UserId,
                    "Appointment Cancelled by Admin",
                    $"Your appointment #{appt.Id} has been cancelled by Admin{(hasPayment ? " and marked for refund" : "")}.{(string.IsNullOrWhiteSpace(reason) ? "" : " Reason: " + reason)}",
                    "x-circle", "rose");
            }
            if (!string.IsNullOrEmpty(appt.Doctor?.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    appt.Doctor.UserId,
                    "Appointment Cancelled by Admin",
                    $"Appointment #{appt.Id} was cancelled by Admin.",
                    "x-circle", "amber");
            }

            await _governance.LogAuditAsync(_userManager.GetUserId(User) ?? "", User.Identity?.Name ?? "Admin",
                "CancelAppointmentWithRefund", "Appointment", id.ToString(),
                $"Cancelled appointment #{id} (Paid: {hasPayment}). Reason: {reason ?? "N/A"}",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            return Json(new { success = true, message = "Appointment cancelled and refund status updated." });
        }

        [HttpPost]
        public async Task<IActionResult> ReassignDoctor(int id, int newDoctorId)
        {
            var appt = await _context.Appointments.FirstOrDefaultAsync(a => a.Id == id);
            if (appt == null) return Json(new { success = false, message = "Appointment not found." });

            var newDoc = await _context.Doctors.FirstOrDefaultAsync(d => d.Id == newDoctorId && !d.IsSuspended);
            if (newDoc == null) return Json(new { success = false, message = "Target doctor not found or suspended." });

            var oldDoctorId = appt.DoctorId;
            appt.DoctorId = newDoc.Id;
            await _context.SaveChangesAsync();

            if (!string.IsNullOrEmpty(appt.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    appt.UserId,
                    "Doctor Reassigned",
                    $"Your appointment #{appt.Id} has been reassigned to Dr. {newDoc.Name}.",
                    "refresh-cw", "blue");
            }
            if (!string.IsNullOrEmpty(newDoc.UserId))
            {
                await _notificationService.CreateAndSendNotificationAsync(
                    newDoc.UserId,
                    "New Appointment Assigned",
                    $"Admin assigned appointment #{appt.Id} to you.",
                    "calendar", "blue");
            }

            await _governance.LogAuditAsync(_userManager.GetUserId(User) ?? "", User.Identity?.Name ?? "Admin",
                "ReassignDoctor", "Appointment", id.ToString(),
                $"Reassigned appointment #{id} from Doctor #{oldDoctorId} to Doctor #{newDoc.Id} ({newDoc.Name})",
                HttpContext.Connection.RemoteIpAddress?.ToString());

            return Json(new { success = true, message = $"Appointment reassigned to {newDoc.Name}." });
        }
        [HttpPost]
        public async Task<IActionResult> Create(Appointment appointment)
        {
            if (ModelState.IsValid)
            {
                _context.Add(appointment);
                await _context.SaveChangesAsync();
                return Json(new { success = true });
            }
            return Json(new { success = false, message = "Invalid data" });
        }
        [HttpPost]
        public async Task<IActionResult> Edit(Appointment appointment)
        {
            if (ModelState.IsValid)
            {
                _context.Update(appointment);
                await _context.SaveChangesAsync();
                return Json(new { success = true });
            }
            return Json(new { success = false, message = "Invalid data" });
        }
        [HttpDelete]
        public async Task<IActionResult> Delete(int id)
        {
            var appointment = await _context.AdminAppointments.FindAsync(id);
            if (appointment != null)
            {
                _context.AdminAppointments.Remove(appointment);
                await _context.SaveChangesAsync();
                return Json(new { success = true });
            }
            return Json(new { success = false });
        }
    }
}
