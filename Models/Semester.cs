using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class Semester
    {
        public int SemesterId { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập mã học kỳ")]
        [StringLength(40)]
        public string Code { get; set; } = string.Empty; // VD: HK1-2026-2027

        [Required(ErrorMessage = "Vui lòng nhập tên học kỳ")]
        [StringLength(120)]
        public string Name { get; set; } = string.Empty; // VD: Học kỳ 1 (2026 - 2027)

        [StringLength(40)]
        public string? AcademicYear { get; set; } // VD: 2026-2027

        [DataType(DataType.Date)]
        public DateTime StartDate { get; set; } = DateTime.Today;

        [DataType(DataType.Date)]
        public DateTime EndDate { get; set; } = DateTime.Today.AddMonths(4);

        public bool IsActive { get; set; }

        public ICollection<Schedule> Schedules { get; set; } = new List<Schedule>();
    }
}
