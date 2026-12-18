using System.Security.Claims;
using TimetableApp.Data;
using TimetableApp.Models;

namespace TimetableApp.Services
{
    public class AuditLogService
    {
        private readonly TimetableContext _context;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public AuditLogService(TimetableContext context, IHttpContextAccessor httpContextAccessor)
        {
            _context = context;
            _httpContextAccessor = httpContextAccessor;
        }

        public async Task LogAsync(
            string action,
            string entityType,
            string? entityId,
            string details,
            int? overrideUserId = null,
            string? overrideUsername = null,
            string? overrideRole = null)
        {
            try
            {
                var user = _httpContextAccessor.HttpContext?.User;
                int? uid = overrideUserId;
                if (!uid.HasValue && int.TryParse(user?.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedUid) && parsedUid > 0)
                {
                    uid = parsedUid;
                }

                var uname = !string.IsNullOrWhiteSpace(overrideUsername)
                    ? overrideUsername
                    : (user?.Identity?.Name ?? "system");

                var role = !string.IsNullOrWhiteSpace(overrideRole)
                    ? overrideRole
                    : (user?.FindFirstValue(ClaimTypes.Role) ?? "Guest");

                var cleanDetails = (details ?? string.Empty).Trim();
                if (cleanDetails.Length > 500) cleanDetails = cleanDetails.Substring(0, 497) + "...";

                _context.AuditLogs.Add(new AuditLog
                {
                    UserId = uid,
                    Username = uname.Length > 80 ? uname.Substring(0, 80) : uname,
                    Role = role.Length > 30 ? role.Substring(0, 30) : role,
                    Action = action,
                    EntityType = entityType,
                    EntityId = entityId,
                    Details = cleanDetails,
                    CreatedAt = DateTime.Now
                });

                await _context.SaveChangesAsync();
            }
            catch
            {
                // Không để lỗi ghi nhật ký làm gián đoạn nghiệp vụ chính
            }
        }
    }
}
