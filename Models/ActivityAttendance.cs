using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class ActivityAttendance
    {
        public int Id { get; set; }

        public int ClassActivityRequestId { get; set; }
        public ClassActivityRequest? ClassActivityRequest { get; set; }

        public int StudentUserId { get; set; }
        public User? StudentUser { get; set; }

        // Present (Có mặt) | Absent (Vắng) | Excused (Có phép)
        [Required]
        [StringLength(20)]
        public string Status { get; set; } = "Present";

        [StringLength(250)]
        public string? Note { get; set; }

        public DateTime MarkedAt { get; set; } = DateTime.Now;
        public int? MarkedByUserId { get; set; }
    }
}
