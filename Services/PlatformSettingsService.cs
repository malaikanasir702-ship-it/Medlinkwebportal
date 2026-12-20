using System;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Services
{
    public class PlatformSettingsService
    {
        private readonly ApplicationDbContext _context;
        private static bool _tableEnsured = false;

        public PlatformSettingsService(ApplicationDbContext context)
        {
            _context = context;
        }

        private async Task EnsureTableAsync()
        {
            if (_tableEnsured) return;

            try
            {
                await _context.Database.ExecuteSqlRawAsync(@"
                    CREATE TABLE IF NOT EXISTS ""PlatformSettings"" (
                        ""Id"" integer PRIMARY KEY,
                        ""ConsultationCommissionPercent"" numeric(5,2) NOT NULL DEFAULT 15.00,
                        ""TriageCommissionPercent"" numeric(5,2) NOT NULL DEFAULT 40.00,
                        ""TriageSessionFee"" numeric(18,2) NOT NULL DEFAULT 499.00,
                        ""LabCommissionPercent"" numeric(5,2) NOT NULL DEFAULT 10.00,
                        ""PharmacyCommissionPercent"" numeric(5,2) NOT NULL DEFAULT 10.00,
                        ""WithdrawalFeePercent"" numeric(5,2) NOT NULL DEFAULT 2.00,
                        ""TourismCommissionPercent"" numeric(5,2) NOT NULL DEFAULT 10.00,
                        ""UpdatedAt"" timestamp without time zone NOT NULL DEFAULT NOW(),
                        ""UpdatedBy"" character varying(256)
                    );
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""TourismCommissionPercent"" numeric(5,2) NOT NULL DEFAULT 10.00;
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""MaintenanceMode"" boolean NOT NULL DEFAULT false;
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""MaintenanceMessage"" character varying(500);
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""AiDoctorEnabled"" boolean NOT NULL DEFAULT true;
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""VideoConsultationsEnabled"" boolean NOT NULL DEFAULT true;
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""PharmacyCheckoutEnabled"" boolean NOT NULL DEFAULT true;
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""LabBookingsEnabled"" boolean NOT NULL DEFAULT true;
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""RegistrationsEnabled"" boolean NOT NULL DEFAULT true;
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""RiderCodLimitPkr"" numeric(18,2) NOT NULL DEFAULT 25000.00;
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""PharmacySlaMinutes"" integer NOT NULL DEFAULT 15;
                    ALTER TABLE ""PlatformSettings"" ADD COLUMN IF NOT EXISTS ""LabSlaHours"" integer NOT NULL DEFAULT 24;
                ");
            }
            catch
            {
                // Ignore if already exists or non-Postgres provider handles via EF
            }

            _tableEnsured = true;
        }

        public async Task<PlatformSettings> GetAsync()
        {
            await EnsureTableAsync();

            var settings = await _context.PlatformSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == 1);

            if (settings != null) return settings;

            settings = new PlatformSettings
            {
                Id = 1,
                ConsultationCommissionPercent = 15.00m,
                TriageCommissionPercent = 40.00m,
                TriageSessionFee = 499.00m,
                LabCommissionPercent = 10.00m,
                PharmacyCommissionPercent = 10.00m,
                WithdrawalFeePercent = 2.00m,
                TourismCommissionPercent = 10.00m,
                UpdatedAt = DateTime.UtcNow,
                UpdatedBy = "System Default"
            };

            try
            {
                _context.PlatformSettings.Add(settings);
                await _context.SaveChangesAsync();
            }
            catch
            {
                // Concurrent insert fallback
                var existing = await _context.PlatformSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1);
                if (existing != null) return existing;
            }

            return settings;
        }

        public async Task<PlatformSettings> UpdateAsync(PlatformSettings input, string? updatedBy)
        {
            await EnsureTableAsync();

            var settings = await _context.PlatformSettings.FirstOrDefaultAsync(x => x.Id == 1);
            if (settings == null)
            {
                settings = new PlatformSettings { Id = 1 };
                _context.PlatformSettings.Add(settings);
            }

            settings.ConsultationCommissionPercent = Math.Clamp(input.ConsultationCommissionPercent, 0m, 100m);
            settings.TriageCommissionPercent = Math.Clamp(input.TriageCommissionPercent, 0m, 100m);
            settings.TriageSessionFee = Math.Max(0m, input.TriageSessionFee);
            settings.LabCommissionPercent = Math.Clamp(input.LabCommissionPercent, 0m, 100m);
            settings.PharmacyCommissionPercent = Math.Clamp(input.PharmacyCommissionPercent, 0m, 100m);
            settings.WithdrawalFeePercent = Math.Clamp(input.WithdrawalFeePercent, 0m, 100m);
            settings.TourismCommissionPercent = Math.Clamp(input.TourismCommissionPercent, 0m, 100m);
            settings.UpdatedAt = DateTime.UtcNow;
            settings.UpdatedBy = updatedBy;

            await _context.SaveChangesAsync();
            return settings;
        }

        public async Task<PlatformSettings> UpdateControlsAsync(PlatformSettings input, string? updatedBy)
        {
            await EnsureTableAsync();

            var settings = await _context.PlatformSettings.FirstOrDefaultAsync(x => x.Id == 1);
            if (settings == null)
            {
                settings = new PlatformSettings { Id = 1 };
                _context.PlatformSettings.Add(settings);
            }

            settings.MaintenanceMode = input.MaintenanceMode;
            settings.MaintenanceMessage = string.IsNullOrWhiteSpace(input.MaintenanceMessage)
                ? "MedLink is undergoing scheduled maintenance. Please try again shortly."
                : input.MaintenanceMessage.Trim();
            settings.AiDoctorEnabled = input.AiDoctorEnabled;
            settings.VideoConsultationsEnabled = input.VideoConsultationsEnabled;
            settings.PharmacyCheckoutEnabled = input.PharmacyCheckoutEnabled;
            settings.LabBookingsEnabled = input.LabBookingsEnabled;
            settings.RegistrationsEnabled = input.RegistrationsEnabled;
            settings.RiderCodLimitPkr = Math.Max(0m, input.RiderCodLimitPkr);
            settings.PharmacySlaMinutes = Math.Clamp(input.PharmacySlaMinutes, 1, 1440);
            settings.LabSlaHours = Math.Clamp(input.LabSlaHours, 1, 720);
            settings.UpdatedAt = DateTime.UtcNow;
            settings.UpdatedBy = updatedBy;

            await _context.SaveChangesAsync();
            return settings;
        }
    }
}

