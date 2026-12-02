using System.ComponentModel.DataAnnotations;

namespace TimetableApp.Models
{
    public class Room
    {
        public int RoomId { get; set; }

        [Required(ErrorMessage = "Vui lòng nhập tên phòng")]
        public string RoomName { get; set; } = string.Empty; // VD: A101, Lab 2

        public int Capacity { get; set; } // Sức chứa
    }
}