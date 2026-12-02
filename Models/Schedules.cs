using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class Schedule
    {
        public int ScheduleId { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập tên lớp")]
        public string ClassName { get; set; } = string.Empty; // VD: CNTT-K21

        // 2 = Thứ 2, 3 = Thứ 3, ..., 7 = Thứ 7
        [Range(2, 7)]
        public int DayOfWeek { get; set; }

        // 1 = Ca 1 (7h-9h30), 2 = Ca 2 (9h30-12h), 3 = Ca 3 (13h-15h30), 4 = Ca 4 (15h30-18h)
        [Range(1, 4)]
        public int TimeSlot { get; set; }

        public string? Note { get; set; } // Ghi chú (có thể để trống)

        // Khóa ngoại liên kết tới 3 bảng danh mục
        public int SubjectId { get; set; }
        public Subject? Subject { get; set; }

        public int TeacherId { get; set; }
        public Teacher? Teacher { get; set; }

        public int RoomId { get; set; }
        public Room? Room { get; set; }
    }
}