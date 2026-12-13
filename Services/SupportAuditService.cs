using System;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using Microsoft.AspNetCore.Http;

namespace MedLinkPortal.Services
{
    public class SupportAuditService
    {
        private readonly ApplicationDbContext _context;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public SupportAuditService(ApplicationDbContext context, IHttpContextAccessor httpContextAccessor)
        {
            _context = context;
            _httpContextAccessor = httpContextAccessor;
        }

        public async Task LogAsync(
            string agentId,
            string action,
            string description,
            int? ticketId = null,
            string? targetUserId = null,
            string? oldValue = null,
            string? newValue = null,
            bool forceFlag = false,
            string? flagReason = null)
        {
            var http = _httpContextAccessor.HttpContext;
            var ip = http?.Connection?.RemoteIpAddress?.ToString() ?? "unknown";
            var ua = http?.Request?.Headers["User-Agent"].ToString();
            if (ua != null && ua.Length > 500) ua = ua[..500];
            var sessionId = http?.TraceIdentifier;

            // Detect off-hours sensitive actions (11 PM - 6 AM PKT / UTC+5)
            var pktNow = DateTime.UtcNow.AddHours(5);
            bool isSensitive = action is "REFUND_INITIATED" or "ORDER_CANCELLED" or "ACCOUNT_SUSPENDED" or "ACCOUNT_UNLOCKED";
            bool isOffHours = pktNow.Hour >= 23 || pktNow.Hour < 6;

            bool isFlagged = forceFlag || (isSensitive && isOffHours);
            string? resolvedFlagReason = flagReason ?? (isSensitive && isOffHours
                ? $"Off-hours sensitive action at {pktNow:HH:mm} PKT"
                : null);

            var log = new SupportAgentAuditLog
            {
                AgentId = agentId,
                Action = action,
                TicketId = ticketId,
                TargetUserId = targetUserId,
                OldValue = oldValue,
                NewValue = newValue,
                Description = description,
                IpAddress = ip,
                UserAgent = ua,
                SessionId = sessionId,
                Timestamp = DateTime.UtcNow,
                IsFlagged = isFlagged,
                FlagReason = resolvedFlagReason
            };

            _context.SupportAgentAuditLogs.Add(log);
            await _context.SaveChangesAsync();
        }

        public async Task LogDataAccessAsync(
            string agentId,
            string patientUserId,
            string resourceName,
            string accessType,
            string purpose,
            string? recordId = null,
            bool isSensitive = false)
        {
            var http = _httpContextAccessor.HttpContext;
            var ip = http?.Connection?.RemoteIpAddress?.ToString() ?? "unknown";

            _context.DataAccessLogs.Add(new DataAccessLog
            {
                AccessedByUserId = agentId,
                AccessedByRole = "SupportAgent",
                PatientUserId = patientUserId,
                ResourceName = resourceName,
                RecordId = recordId,
                AccessType = accessType,
                IpAddress = ip,
                Timestamp = DateTime.UtcNow,
                Purpose = purpose
            });
            await _context.SaveChangesAsync();

            await LogAsync(
                agentId,
                isSensitive ? "SENSITIVE_MEDICAL_ACCESS" : "PATIENT_PROFILE_VIEWED",
                $"Agent accessed {resourceName} ({accessType}) for patient {patientUserId}. Purpose: {purpose}",
                null,
                patientUserId,
                null,
                resourceName,
                forceFlag: false);
        }
    }
}

