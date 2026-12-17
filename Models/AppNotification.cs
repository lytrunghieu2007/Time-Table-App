namespace TimetableApp.Models
{
    public class AppNotification
    {
        public int Id { get; set; }

        public int UserId { get; set; }
        public User? User { get; set; }

        public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;

        // MakeupConflict | MakeupRequest | ActivityRequest | PasswordReset | Info
        public string Type { get; set; } = "Info";

        public bool IsRead { get; set; }
        public string? RelatedUrl { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
