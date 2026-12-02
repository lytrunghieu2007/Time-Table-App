using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class Subject
    {
        public int SubjectId { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập mã môn")]
        public string SubjectCode { get; set; } = string.Empty;

        [Required(ErrorMessage = "Vui lòng nhập tên môn")]
        public string SubjectName { get; set; } = string.Empty;

        [Range(1, 10, ErrorMessage = "Số tín chỉ từ 1 đến 10")]
        public int Credits { get; set; }
    }
}