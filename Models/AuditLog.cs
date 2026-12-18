using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class AuditLog
    {
        public int Id { get; set; }

        public int? UserId { get; set; }

        [StringLength(80)]
        public string Username { get; set; } = string.Empty;

        [StringLength(30)]
        public string Role { get; set; } = string.Empty;

        // VD: Create, Update, Delete, Approve, Reject, ResetPassword, SetActiveSemester, Attendance, LoginLocked
        [Required]
        [StringLength(60)]
        public string Action { get; set; } = string.Empty;

        // VD: Schedule, MakeupRequest, ClassActivity, Semester, User, Security
        [Required]
        [StringLength(60)]
        public string EntityType { get; set; } = string.Empty;

        [StringLength(60)]
        public string? EntityId { get; set; }

        [StringLength(500)]
        public string Details { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
