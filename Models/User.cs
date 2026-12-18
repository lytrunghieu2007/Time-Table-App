using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class User
    {
        public int Id { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập tên đăng nhập")]
        public string Username { get; set; } = string.Empty;

        [Required(ErrorMessage = "Vui lòng nhập mật khẩu")]
        public string Password { get; set; } = string.Empty;

        [Required]
        public string Role { get; set; } = "Student"; // Admin | Teacher | Student

        public string? FullName { get; set; }

        [DataType(DataType.Date)]
        public DateTime? DateOfBirth { get; set; }

        public string? Gender { get; set; } // Nam | Nữ | Khác

        [EmailAddress(ErrorMessage = "Email không hợp lệ")]
        public string? SchoolEmail { get; set; }

        // Tên lớp hiển thị (đồng bộ với SchoolClass.ClassCode)
        public string? ClassName { get; set; }

        // Liên kết tới bảng Classes (dành cho Sinh viên)
        public int? ClassId { get; set; }
        public SchoolClass? SchoolClass { get; set; }

        // Liên kết tới bảng Teachers (dành cho Giảng viên)
        public int? TeacherId { get; set; }
        public Teacher? Teacher { get; set; }

        public bool MustChangePassword { get; set; }

        // Trạng thái phê duyệt tài khoản: Approved (Đã duyệt) | Pending (Chờ GVCN/Admin duyệt) | Rejected (Từ chối)
        [Required]
        [StringLength(20)]
        public string ApprovalStatus { get; set; } = "Approved";

        public DateTime? RegisteredAt { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public int? ApprovedByUserId { get; set; }

        [StringLength(300)]
        public string? RejectionReason { get; set; }
    }
}
