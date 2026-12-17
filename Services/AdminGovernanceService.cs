using System;
using System.Threading.Tasks;
using MedLinkPortal.Models;
using Microsoft.EntityFrameworkCore;

namespace MedLinkPortal.Services
{
    public interface IAdminGovernanceService
    {
        Task LogViolationAsync(string senderId, string? receiverId, string attemptedContent, string reason, string channel);
        Task LogAuditAsync(string adminUserId, string adminEmail, string action, string targetType, string targetId, string details, string? ipAddress = null);
        Task<(bool IsMuted, string? Reason)> GetChatMuteStatusAsync(string userId);
    }

    public class AdminGovernanceService : IAdminGovernanceService
    {
        private readonly ApplicationDbContext _context;

        public AdminGovernanceService(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task LogViolationAsync(string senderId, string? receiverId, string attemptedContent, string reason, string channel)
        {
            try
            {
                var truncated = attemptedContent.Length > 500
                    ? attemptedContent.Substring(0, 500) + "..."
                    : attemptedContent;

                _context.MessageViolationLogs.Add(new MessageViolationLog
                {
                    SenderId = senderId,
                    ReceiverId = receiverId,
                    AttemptedContent = truncated,
                    ViolationReason = reason,
                    Channel = channel,
                    CreatedAt = DateTime.UtcNow
                });
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AdminGovernanceService] LogViolation failed: {ex.Message}");
            }
        }

        public async Task LogAuditAsync(string adminUserId, string adminEmail, string action, string targetType, string targetId, string details, string? ipAddress = null)
        {
            try
            {
                _context.AdminAuditLogs.Add(new AdminAuditLog
                {
                    AdminUserId = adminUserId,
                    AdminEmail = adminEmail,
                    Action = action,
                    TargetType = targetType,
                    TargetId = targetId,
                    Details = details,
                    IpAddress = ipAddress,
                    CreatedAt = DateTime.UtcNow
                });
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AdminGovernanceService] LogAudit failed: {ex.Message}");
            }
        }

        public async Task<(bool IsMuted, string? Reason)> GetChatMuteStatusAsync(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return (false, null);

            var user = await _context.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.IsChatMuted, u.ChatMuteReason })
                .FirstOrDefaultAsync();

            return user == null ? (false, null) : (user.IsChatMuted, user.ChatMuteReason);
        }
    }
}

