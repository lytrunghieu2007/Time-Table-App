using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class Period
    {
        public int PeriodId { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập số tiết")]
        [Range(1, 15, ErrorMessage = "Số tiết phải từ 1 đến 15")]
        public int PeriodNumber { get; set; } // VD: 1, 2, 3, 4, 5

        [Required(ErrorMessage = "Vui lòng nhập tên tiết")]
        public string PeriodName { get; set; } = string.Empty; // VD: Tiết 1, Tiết 2...

        public string? TimeRange { get; set; } // VD: 06:45 - 07:35 (tùy chọn)
    }
}
