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
    }
}
