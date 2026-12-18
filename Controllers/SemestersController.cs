using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

namespace TimetableApp.Controllers
{
    [Authorize(Roles = "Admin")]
    public class SemestersController : Controller
    {
        private readonly TimetableContext _context;
        private readonly LanguageService _lang;
        private readonly AuditLogService _audit;

        public SemestersController(TimetableContext context, LanguageService lang, AuditLogService audit)
        {
            _context = context;
            _lang = lang;
            _audit = audit;
        }

        public async Task<IActionResult> Index()
        {
            var semesters = await _context.Semesters
                .OrderByDescending(s => s.IsActive)
                .ThenByDescending(s => s.StartDate)
                .ToListAsync();

            var counts = await _context.Schedules
                .Where(s => s.SemesterId != null)
                .GroupBy(s => s.SemesterId!.Value)
                .ToDictionaryAsync(g => g.Key, g => g.Count());

            ViewBag.ScheduleCounts = counts;
            ViewBag.UnassignedCount = await _context.Schedules.CountAsync(s => s.SemesterId == null);
            return View(semesters);
        }

        [HttpGet]
        public IActionResult Create()
        {
            return View(new Semester
            {
                AcademicYear = $"{DateTime.Today.Year}-{DateTime.Today.Year + 1}",
                StartDate = DateTime.Today,
                EndDate = DateTime.Today.AddMonths(4),
                IsActive = false
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Semester sem)
        {
            sem.Code = (sem.Code ?? string.Empty).Trim();
            sem.Name = (sem.Name ?? string.Empty).Trim();
            sem.AcademicYear = string.IsNullOrWhiteSpace(sem.AcademicYear) ? null : sem.AcademicYear.Trim();

            if (sem.EndDate.Date < sem.StartDate.Date)
            {
                ModelState.AddModelError(nameof(Semester.EndDate), _lang.T("Ngày kết thúc phải >= ngày bắt đầu!", "End date must be >= start date!"));
            }

            if (await _context.Semesters.AnyAsync(s => s.Code.ToLower() == sem.Code.ToLower()))
            {
                ModelState.AddModelError(nameof(Semester.Code), _lang.T($"Mã học kỳ '{sem.Code}' đã tồn tại!", $"Semester code '{sem.Code}' already exists!"));
            }

            if (ModelState.IsValid)
            {
                if (sem.IsActive)
                {
                    var others = await _context.Semesters.Where(s => s.IsActive).ToListAsync();
                    foreach (var o in others) o.IsActive = false;
                }

                _context.Semesters.Add(sem);
                await _context.SaveChangesAsync();

                await _audit.LogAsync("Create", "Semester", sem.SemesterId.ToString(),
                    $"Tạo học kỳ {sem.Code} - {sem.Name} ({sem.StartDate:dd/MM/yyyy} → {sem.EndDate:dd/MM/yyyy}, Active={sem.IsActive}).");

                TempData["Success"] = _lang.T($"Đã tạo học kỳ '{sem.Name}'!", $"Created semester '{sem.Name}'!");
                return RedirectToAction(nameof(Index));
            }
            return View(sem);
        }

        [HttpGet]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();
            var sem = await _context.Semesters.FindAsync(id);
            if (sem == null) return NotFound();
            return View(sem);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, Semester sem)
        {
            if (id != sem.SemesterId) return NotFound();

            sem.Code = (sem.Code ?? string.Empty).Trim();
            sem.Name = (sem.Name ?? string.Empty).Trim();
            sem.AcademicYear = string.IsNullOrWhiteSpace(sem.AcademicYear) ? null : sem.AcademicYear.Trim();

            if (sem.EndDate.Date < sem.StartDate.Date)
            {
                ModelState.AddModelError(nameof(Semester.EndDate), _lang.T("Ngày kết thúc phải >= ngày bắt đầu!", "End date must be >= start date!"));
            }

            if (await _context.Semesters.AnyAsync(s => s.Code.ToLower() == sem.Code.ToLower() && s.SemesterId != id))
            {
                ModelState.AddModelError(nameof(Semester.Code), _lang.T($"Mã học kỳ '{sem.Code}' đã tồn tại!", $"Semester code '{sem.Code}' already exists!"));
            }

            if (ModelState.IsValid)
            {
                if (sem.IsActive)
                {
                    var others = await _context.Semesters.Where(s => s.IsActive && s.SemesterId != id).ToListAsync();
                    foreach (var o in others) o.IsActive = false;
                }

                _context.Update(sem);
                await _context.SaveChangesAsync();

                await _audit.LogAsync("Update", "Semester", sem.SemesterId.ToString(),
                    $"Cập nhật học kỳ {sem.Code} - {sem.Name} ({sem.StartDate:dd/MM/yyyy} → {sem.EndDate:dd/MM/yyyy}, Active={sem.IsActive}).");

                TempData["Success"] = _lang.T($"Đã cập nhật học kỳ '{sem.Name}'!", $"Updated semester '{sem.Name}'!");
                return RedirectToAction(nameof(Index));
            }
            return View(sem);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetActive(int id)
        {
            var target = await _context.Semesters.FindAsync(id);
            if (target == null) return NotFound();

            var all = await _context.Semesters.ToListAsync();
            foreach (var s in all)
            {
                s.IsActive = s.SemesterId == id;
            }
            await _context.SaveChangesAsync();

            await _audit.LogAsync("SetActiveSemester", "Semester", target.SemesterId.ToString(),
                $"Chuyển học kỳ đang hoạt động sang {target.Code} ({target.Name}).");

            TempData["Success"] = _lang.T($"Đã kích hoạt học kỳ hiện hành: {target.Name}!", $"Active semester switched to: {target.Name}!");
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AssignUnlinkedToActive()
        {
            var active = await _context.Semesters.FirstOrDefaultAsync(s => s.IsActive)
                ?? await _context.Semesters.OrderByDescending(s => s.StartDate).FirstOrDefaultAsync();
            if (active == null)
            {
                TempData["Error"] = _lang.T("Chưa có học kỳ nào trong hệ thống!", "No semester exists yet!");
                return RedirectToAction(nameof(Index));
            }

            var unlinked = await _context.Schedules.Where(s => s.SemesterId == null).ToListAsync();
            foreach (var sc in unlinked) sc.SemesterId = active.SemesterId;
            await _context.SaveChangesAsync();

            await _audit.LogAsync("AssignSchedules", "Semester", active.SemesterId.ToString(),
                $"Gắn {unlinked.Count} lịch học chưa phân kỳ vào học kỳ {active.Code}.");

            TempData["Success"] = _lang.T($"Đã gắn {unlinked.Count} lịch học vào học kỳ '{active.Name}'!", $"Assigned {unlinked.Count} schedule(s) to '{active.Name}'!");
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var sem = await _context.Semesters.FindAsync(id);
            if (sem != null)
            {
                var name = sem.Name;
                var code = sem.Code;
                _context.Semesters.Remove(sem);
                await _context.SaveChangesAsync();

                await _audit.LogAsync("Delete", "Semester", id.ToString(),
                    $"Xóa học kỳ {code} - {name} (các lịch học liên quan giữ nguyên, chỉ gỡ liên kết học kỳ).");

                TempData["Success"] = _lang.T($"Đã xóa học kỳ '{name}'.", $"Deleted semester '{name}'.");
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
