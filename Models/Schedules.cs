using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class Schedule
    {
        public int ScheduleId { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập tên lớp")]
        public string ClassName { get; set; } = string.Empty; // Hỗ trợ 1 lớp (VD: CNTT-K21A) hoặc nhiều lớp ghép (VD: CNTT-K21A, CNTT-K21B)

        // 2 = Thứ 2, 3 = Thứ 3, ..., 7 = Thứ 7, 8 = Chủ nhật
        [Range(2, 8, ErrorMessage = "Vui lòng chọn thứ hợp lệ (Thứ 2 đến Chủ nhật)")]
        public int DayOfWeek { get; set; }

        // Tiết bắt đầu (VD: Tiết 1, Tiết 6)
        [Range(1, 15, ErrorMessage = "Vui lòng chọn tiết bắt đầu hợp lệ")]
        public int StartPeriod { get; set; }

        // Tiết kết thúc (VD: Tiết 4, Tiết 5, Tiết 9, Tiết 10)
        [Range(1, 15, ErrorMessage = "Vui lòng chọn tiết kết thúc hợp lệ")]
        public int EndPeriod { get; set; }

        // Khoảng ngày áp dụng lịch học (để trống = áp dụng mọi tuần)
        [DataType(DataType.Date)]
        public DateTime? StartDate { get; set; }

        [DataType(DataType.Date)]
        public DateTime? EndDate { get; set; }

        // Loại lịch: Regular (Cố định) | Makeup (Dạy bù đã duyệt)
        public string ScheduleType { get; set; } = "Regular";

        public string? Note { get; set; } // Ghi chú (có thể để trống)

        // Khóa ngoại liên kết tới 3 bảng danh mục
        public int SubjectId { get; set; }
        public Subject? Subject { get; set; }

        public int TeacherId { get; set; }
        public Teacher? Teacher { get; set; }

        public int RoomId { get; set; }
        public Room? Room { get; set; }

        // Học kỳ áp dụng (tùy chọn để phân tách lịch học theo từng Học kỳ / Năm học)
        public int? SemesterId { get; set; }
        public Semester? Semester { get; set; }

        // Tách danh sách từng lớp riêng lẻ (dùng cho chức năng ghép lớp học chung)
        public List<string> GetClassList()
        {
            if (string.IsNullOrWhiteSpace(ClassName)) return new List<string>();
            return ClassName
                .Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public bool IsCombinedClass => GetClassList().Count > 1;
    }
}