using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class PasswordResetRequest
    {
        public int Id { get; set; }

        public int UserId { get; set; }
        public User? User { get; set; }

        [Required]
        public string RequestedIdentifier { get; set; } = string.Empty;

        public string Status { get; set; } = "Pending"; // Pending | Completed

        public DateTime RequestedAt { get; set; } = DateTime.Now;

        public int? HandledByAdminId { get; set; }
        public DateTime? HandledAt { get; set; }
        public string? AdminNote { get; set; }
    }
}
