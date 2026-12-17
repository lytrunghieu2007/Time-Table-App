using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class PersonalEvent
    {
        public int Id { get; set; }

        public int UserId { get; set; }
        public User? User { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập nội dung lịch cá nhân")]
        public string Title { get; set; } = string.Empty;

        [DataType(DataType.Date)]
        public DateTime TargetDate { get; set; }

        [Range(2, 8, ErrorMessage = "Thứ trong tuần phải từ Thứ 2 đến Chủ nhật")]
        public int DayOfWeek { get; set; }

        [Range(1, 15, ErrorMessage = "Tiết bắt đầu phải từ 1 đến 15")]
        public int StartPeriod { get; set; }

        [Range(1, 15, ErrorMessage = "Tiết kết thúc phải từ 1 đến 15")]
        public int EndPeriod { get; set; }

        public string? Location { get; set; } // Địa điểm (VD: Thư viện, Phòng tự học, Online...)

        public string? Note { get; set; }

        // Tự động bật true khi có lịch học bù mới trùng khung giờ
        public bool IsConflictWithMakeup { get; set; }
        public string? ConflictMessage { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
