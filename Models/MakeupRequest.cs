using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class MakeupRequest
    {
        public int Id { get; set; }

        public int TeacherId { get; set; }
        public Teacher? Teacher { get; set; }

        // Loại yêu cầu: "Reschedule" (Đổi/Di chuyển buổi: xóa cũ + thêm mới) | "CancelSession" (Xóa/Xin nghỉ buổi cũ) | "MakeupOnly" (Thêm buổi dạy bù)
        [Required]
        public string RequestType { get; set; } = "MakeupOnly";

        [Required(ErrorMessage = "Vui lòng chọn lớp học")]
        public string ClassName { get; set; } = string.Empty;

        public int SubjectId { get; set; }
        public Subject? Subject { get; set; }

        // Thông tin buổi học CŨ cần xóa / di chuyển (áp dụng cho Reschedule & CancelSession)
        public int? OriginalScheduleId { get; set; }

        [DataType(DataType.Date)]
        public DateTime? OriginalDate { get; set; }

        public int? OriginalStartPeriod { get; set; }
        public int? OriginalEndPeriod { get; set; }
        public string? OriginalRoomName { get; set; }

        // Thông tin buổi dạy bù MỚI (tùy chọn khi RequestType == "CancelSession")
        public int? RoomId { get; set; }
        public Room? Room { get; set; }

        [DataType(DataType.Date)]
        public DateTime TargetDate { get; set; }

        [Range(2, 8, ErrorMessage = "Ngày dạy bù phải từ Thứ 2 đến Chủ nhật")]
        public int DayOfWeek { get; set; }

        [Range(1, 15, ErrorMessage = "Tiết bắt đầu phải từ 1 đến 15")]
        public int StartPeriod { get; set; }

        [Range(1, 15, ErrorMessage = "Tiết kết thúc phải từ 1 đến 15")]
        public int EndPeriod { get; set; }

        public string? Reason { get; set; }

        // Pending | Approved | Rejected | Cancelled
        public string Status { get; set; } = "Pending";

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public int? ReviewedByAdminId { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string? RejectReason { get; set; }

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
