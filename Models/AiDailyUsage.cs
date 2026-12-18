using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class AiDailyUsage
    {
        public int Id { get; set; }

        public int UserId { get; set; }
        public User? User { get; set; }

        // Ngày sử dụng định dạng yyyy-MM-dd (VD: "2026-12-17")
        [Required]
        [MaxLength(10)]
        public string UsageDate { get; set; } = string.Empty;

        // Số lượt gọi Gemini Cloud AI thực tế trong ngày (không tính các lượt trúng Cache SHA-256 hoặc đọc nội bộ)
        public int UsedCount { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }
}
