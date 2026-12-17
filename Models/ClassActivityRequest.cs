using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class ClassActivityRequest
    {
        public int Id { get; set; }

        public int ClassId { get; set; }
        public SchoolClass? SchoolClass { get; set; }

        public int CreatedByUserId { get; set; }
        public User? CreatedByUser { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập tên hoạt động")]
        public string Title { get; set; } = string.Empty;

        [Required]
        public string ActivityType { get; set; } = "Sinh hoạt lớp"; // Sinh hoạt lớp | Trao đổi học tập | Đại hội chi đoàn | Hoạt động CLB / Khác

        // Phòng học trong danh mục (tùy chọn nếu tổ chức tại địa điểm ngoài phòng học như Hội trường đa năng)
        public int? RoomId { get; set; }
        public Room? Room { get; set; }

        // Địa điểm ngoài danh mục phòng học (VD: Hội trường đa năng, Sân trường, Online...)
        public string? CustomLocation { get; set; }

        // Phạm vi tham gia: "All" (Tất cả SV trong lớp) | "Selected" (Chỉ những SV được chọn)
        [Required]
        public string ParticipantScope { get; set; } = "All";

        // Danh sách UserId sinh viên tham gia cách nhau dấu phẩy khi ParticipantScope == "Selected" (VD: "2,7")
        public string? ParticipantUserIds { get; set; }

        // Ghi chú thành phần tham gia (VD: "Bí thư, Phó bí thư chi đoàn")
        public string? ParticipantNote { get; set; }

        [DataType(DataType.Date)]
        public DateTime TargetDate { get; set; }

        [Range(2, 8, ErrorMessage = "Ngày tổ chức phải từ Thứ 2 đến Chủ nhật")]
        public int DayOfWeek { get; set; }

        [Range(1, 15, ErrorMessage = "Tiết bắt đầu phải từ 1 đến 15")]
        public int StartPeriod { get; set; }

        [Range(1, 15, ErrorMessage = "Tiết kết thúc phải từ 1 đến 15")]
        public int EndPeriod { get; set; }

        public string? Description { get; set; }

        // Pending | Approved | Rejected
        public string Status { get; set; } = "Pending";

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public int? ApprovedByUserId { get; set; }
        public string? ApprovedByRole { get; set; } // Admin | GVCN
        public DateTime? ApprovedAt { get; set; }
        public string? RejectReason { get; set; }

        public List<int> GetParticipantUserIdList()
        {
            if (string.IsNullOrWhiteSpace(ParticipantUserIds)) return new List<int>();
            return ParticipantUserIds
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s.Trim(), out var id) ? id : 0)
                .Where(id => id > 0)
                .Distinct()
                .ToList();
        }

        public string DisplayLocation => !string.IsNullOrWhiteSpace(CustomLocation)
            ? CustomLocation.Trim()
            : (Room?.RoomName ?? string.Empty);

        public bool IsStudentIncluded(int userId)
        {
            if (string.Equals(ParticipantScope, "Selected", StringComparison.OrdinalIgnoreCase))
            {
                return GetParticipantUserIdList().Contains(userId);
            }
            return true;
        }
    }
}
