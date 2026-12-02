using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class Teacher
    {
        public int TeacherId { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập họ tên giảng viên")]
        public string FullName { get; set; } = string.Empty;

        [EmailAddress(ErrorMessage = "Email không hợp lệ")]
        public string Email { get; set; } = string.Empty;

        public string Department { get; set; } = string.Empty; 
    }
}