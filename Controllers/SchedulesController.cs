using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TimetableApp.Data;
using TimetableApp.Models;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;

namespace TimetableApp.Controllers
{
    public class SchedulesController : Controller
    {
        private readonly TimetableContext _context;

        public SchedulesController(TimetableContext context)
        {
            _context = context;
        }

        // Hàm phụ trợ: Nạp dữ liệu cho 3 Dropdown Môn học, Giảng viên, Phòng học
        private void PopulateDropdowns(Schedule? schedule = null)
        {
            ViewBag.SubjectId = new SelectList(_context.Subjects, "SubjectId", "SubjectName", schedule?.SubjectId);
            ViewBag.TeacherId = new SelectList(_context.Teachers, "TeacherId", "FullName", schedule?.TeacherId);
            ViewBag.RoomId = new SelectList(_context.Rooms, "RoomId", "RoomName", schedule?.RoomId);
        }

        // Hàm phụ trợ: Kiểm tra trùng Phòng học, Giảng viên và Lớp học
        private async Task<string?> CheckConflictAsync(Schedule schedule)
        {
            // 1. Kiểm tra trùng Phòng học (cùng Thứ, cùng Ca, khác chính lịch đang sửa)
            var roomConflict = await _context.Schedules
                .Include(s => s.Subject)
                .FirstOrDefaultAsync(s => s.ScheduleId != schedule.ScheduleId
                                       && s.DayOfWeek == schedule.DayOfWeek
                                       && s.TimeSlot == schedule.TimeSlot
                                       && s.RoomId == schedule.RoomId);
            if (roomConflict != null)
                return $"Trùng phòng: Phòng này đã xếp cho lớp {roomConflict.ClassName} (môn {roomConflict.Subject?.SubjectName}) vào khung giờ này!";

            // 2. Kiểm tra trùng Giảng viên
            var teacherConflict = await _context.Schedules
                .Include(s => s.Subject)
                .FirstOrDefaultAsync(s => s.ScheduleId != schedule.ScheduleId
                                       && s.DayOfWeek == schedule.DayOfWeek
                                       && s.TimeSlot == schedule.TimeSlot
                                       && s.TeacherId == schedule.TeacherId);
            if (teacherConflict != null)
                return $"Trùng giảng viên: Giảng viên này đã dạy lớp {teacherConflict.ClassName} (môn {teacherConflict.Subject?.SubjectName}) vào khung giờ này!";

            // 3. Kiểm tra trùng Lớp học
            var classConflict = await _context.Schedules
                .Include(s => s.Subject)
                .FirstOrDefaultAsync(s => s.ScheduleId != schedule.ScheduleId
                                       && s.DayOfWeek == schedule.DayOfWeek
                                       && s.TimeSlot == schedule.TimeSlot
                                       && s.ClassName.ToLower() == schedule.ClassName.Trim().ToLower());
            if (classConflict != null)
                return $"Trùng lịch lớp: Lớp {schedule.ClassName} đã có lịch học môn {classConflict.Subject?.SubjectName} vào khung giờ này!";

            return null;
        }

        // 1. DANH SÁCH LỊCH HỌC
        // 1. HIỂN THỊ LƯỚI THỜI KHÓA BIỂU & LỌC DỮ LIỆU
        [Authorize]
        public async Task<IActionResult> Index(string? className, int? teacherId, int? roomId)
        {
            var query = _context.Schedules
                .Include(s => s.Subject)
                .Include(s => s.Teacher)
                .Include(s => s.Room)
                .AsQueryable();

            bool isStudent = User.IsInRole("Student");
            string? studentClass = User.FindFirstValue("ClassName");

            if (isStudent)
            {
                // Tự động khóa lịch theo đúng lớp của sinh viên đang đăng nhập
                if (!string.IsNullOrWhiteSpace(studentClass))
                {
                    query = query.Where(s => s.ClassName.ToLower() == studentClass.Trim().ToLower());
                }
                else
                {
                    query = query.Where(s => false);
                }
            }
            else if (!string.IsNullOrEmpty(className))
            {
                // Admin được tự do chọn lọc theo lớp bất kỳ
                query = query.Where(s => s.ClassName == className);
            }

            if (teacherId.HasValue)
            {
                query = query.Where(s => s.TeacherId == teacherId.Value);
            }
            if (roomId.HasValue)
            {
                query = query.Where(s => s.RoomId == roomId.Value);
            }

            var classList = await _context.Schedules
                .Select(s => s.ClassName)
                .Distinct()
                .OrderBy(c => c)
                .ToListAsync();

            ViewBag.IsStudent = isStudent;
            ViewBag.StudentClass = studentClass;
            ViewBag.ClassList = classList;
            ViewBag.SelectedClass = className;
            ViewBag.TeacherList = new SelectList(_context.Teachers, "TeacherId", "FullName", teacherId);
            ViewBag.RoomList = new SelectList(_context.Rooms, "RoomId", "RoomName", roomId);

            var schedules = await query
                .OrderBy(s => s.DayOfWeek)
                .ThenBy(s => s.TimeSlot)
                .ToListAsync();

            return View(schedules);
        }

        // 2a. XẾP LỊCH MỚI (GET)
        [HttpGet]
        public IActionResult Create()
        {
            PopulateDropdowns();
            return View();
        }

        // 2b. XẾP LỊCH MỚI (POST)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Schedule schedule)
        {
            schedule.ClassName = schedule.ClassName.Trim();

            // Kiểm tra trùng lịch trước khi lưu
            var conflictError = await CheckConflictAsync(schedule);
            if (conflictError != null)
            {
                ModelState.AddModelError(string.Empty, conflictError);
            }

            if (ModelState.IsValid)
            {
                _context.Add(schedule);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }

            PopulateDropdowns(schedule);
            return View(schedule);
        }

        // 3a. SỬA LỊCH (GET)
        [HttpGet]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();

            var schedule = await _context.Schedules.FindAsync(id);
            if (schedule == null) return NotFound();

            PopulateDropdowns(schedule);
            return View(schedule);
        }

        // 3b. SỬA LỊCH (POST)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, Schedule schedule)
        {
            if (id != schedule.ScheduleId) return NotFound();

            schedule.ClassName = schedule.ClassName.Trim();

            // Kiểm tra trùng lịch (tự động bỏ qua chính bản ghi đang sửa)
            var conflictError = await CheckConflictAsync(schedule);
            if (conflictError != null)
            {
                ModelState.AddModelError(string.Empty, conflictError);
            }

            if (ModelState.IsValid)
            {
                _context.Update(schedule);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }

            PopulateDropdowns(schedule);
            return View(schedule);
        }

        // 4a. XÓA LỊCH (GET)
        [HttpGet]
        public async Task<IActionResult> Delete(int? id)
        {
            if (id == null) return NotFound();

            var schedule = await _context.Schedules
                .Include(s => s.Subject)
                .Include(s => s.Teacher)
                .Include(s => s.Room)
                .FirstOrDefaultAsync(m => m.ScheduleId == id);

            if (schedule == null) return NotFound();

            return View(schedule);
        }

        // 4b. XÓA LỊCH (POST)
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var schedule = await _context.Schedules.FindAsync(id);
            if (schedule != null)
            {
                _context.Schedules.Remove(schedule);
                await _context.SaveChangesAsync();
            }
            return RedirectToAction(nameof(Index));
        }
    }
}