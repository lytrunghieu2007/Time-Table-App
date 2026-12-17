using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class SchoolClass
    {
        [Key]
        public int ClassId { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập mã/tên lớp")]
        public string ClassCode { get; set; } = string.Empty; // VD: KTPM.KNU K24A, CNTT-K21A

        public string? Department { get; set; } // Khoa / Viện

        // Giảng viên chủ nhiệm lớp (do Admin chỉ định)
        public int? HomeroomTeacherId { get; set; }
        public Teacher? HomeroomTeacher { get; set; }

        // Lớp trưởng & Bí thư (ID của tài khoản Student trong lớp, do Admin cấp quyền)
        public int? MonitorUserId { get; set; }
        public int? SecretaryUserId { get; set; }

        public ICollection<User> Students { get; set; } = new List<User>();
    }
}
