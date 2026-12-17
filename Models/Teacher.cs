using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class Teacher
    {
        public int TeacherId { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập họ tên giảng viên")]
        public string FullName { get; set; } = string.Empty;

        [DataType(DataType.Date)]
        public DateTime? DateOfBirth { get; set; }

        [EmailAddress(ErrorMessage = "Email không hợp lệ")]
        public string Email { get; set; } = string.Empty;

        public string Department { get; set; } = string.Empty; // Khoa / Viện

        // Danh sách môn học giảng viên này phụ trách giảng dạy
        public ICollection<TeacherSubject> TeacherSubjects { get; set; } = new List<TeacherSubject>();
    }
}
