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
        public string Role { get; set; } = "Student";

        // Lớp học của sinh viên (Admin có thể để trống)
        public string? ClassName { get; set; }
    }
}