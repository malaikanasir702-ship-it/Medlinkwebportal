using System;
using System.Linq;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Services
{
    public class SupportSLAService
    {
        private readonly ApplicationDbContext _context;

        private static readonly string[] EmergencyKeywords = new[]
        {
            "emergency", "dying", "chest pain", "unconscious", "heart attack", "stroke", "bleeding", "suicide"
        };

        public SupportSLAService(ApplicationDbContext context)
        {
            _context = context;
        }

        public (string Priority, bool IsMedicalEmergency) DetermineAutoPriority(string category, string? subCategory, string subject, string description)
        {
            var combined = $"{category} {subCategory} {subject} {description}".ToLowerInvariant();
            bool isEmergency = EmergencyKeywords.Any(k => combined.Contains(k));
            if (isEmergency)
            {
                return ("Urgent", true);
            }

            if (combined.Contains("hacked") || combined.Contains("unauthorized access") || combined.Contains("compromised"))
            {
                return ("Urgent", false);
            }

            if (category.Equals("Payment", StringComparison.OrdinalIgnoreCase) ||
                category.Equals("Order", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("not delivered") ||
                combined.Contains("refund"))
            {
                return ("High", false);
            }

            if (category.Equals("Technical", StringComparison.OrdinalIgnoreCase) ||
                category.Equals("Appointment", StringComparison.OrdinalIgnoreCase) ||
                category.Equals("Lab", StringComparison.OrdinalIgnoreCase))
            {
                return ("Medium", false);
            }

            return ("Low", false);
        }

        public async Task<DateTime> ComputeSlaDeadlineAsync(string priority, DateTime createdAtUtc)
        {
            var cfg = await _context.SupportSLAConfigs
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Priority == priority);

            int resolutionHours = cfg?.ResolutionHours ?? priority switch
            {
                "Urgent" => 4,
                "High" => 8,
                "Medium" => 24,
                _ => 72
            };

            return createdAtUtc.AddHours(resolutionHours);
        }
    }
}

