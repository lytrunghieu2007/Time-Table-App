using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

namespace TimetableApp.Controllers
{
    [Authorize]
    public class PersonalEventsController : Controller
    {
        private readonly TimetableContext _context;
        private readonly LanguageService _lang;
        private readonly AiMediaExtractService _mediaExtract;

        public PersonalEventsController(TimetableContext context, LanguageService lang, AiMediaExtractService mediaExtract)
        {
            _context = context;
            _lang = lang;
            _mediaExtract = mediaExtract;
        }

        private int GetCurrentUserId()
        {
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id);
            return id;
        }

        private static int ToVnDayOfWeek(DateTime date)
        {
            return date.DayOfWeek == System.DayOfWeek.Sunday ? 8 : (int)date.DayOfWeek + 1;
        }

        // Thêm lịch tự do cá nhân vào ô trống (Sáng / Chiều / Tối, kèm Địa điểm)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(string title, string? location, DateTime targetDate, int startPeriod, int endPeriod, string? note, string? returnWeekDate)
        {
            var userId = GetCurrentUserId();
            if (userId <= 0) return RedirectToAction("Login", "Account");

            title = (title ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(title))
            {
                TempData["Error"] = _lang.T("Vui lòng nhập tiêu đề lịch cá nhân!", "Please enter a title for your personal event!");
                return RedirectToAction("Index", "Schedules", new { weekDate = returnWeekDate ?? targetDate.ToString("yyyy-MM-dd") });
            }

            if (endPeriod < startPeriod)
            {
                (startPeriod, endPeriod) = (endPeriod, startPeriod);
            }

            var ev = new PersonalEvent
            {
                UserId = userId,
                Title = title,
                Location = string.IsNullOrWhiteSpace(location) ? null : location.Trim(),
                TargetDate = targetDate.Date,
                DayOfWeek = ToVnDayOfWeek(targetDate.Date),
                StartPeriod = startPeriod,
                EndPeriod = endPeriod,
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
                IsConflictWithMakeup = false,
                CreatedAt = DateTime.Now
            };

            _context.PersonalEvents.Add(ev);
            await _context.SaveChangesAsync();

            TempData["Success"] = _lang.T($"Đã thêm lịch tự do cá nhân: {ev.Title}!", $"Added personal event: {ev.Title}!");
            return RedirectToAction("Index", "Schedules", new { weekDate = returnWeekDate ?? targetDate.ToString("yyyy-MM-dd") });
        }

        // Dời lịch tự do cá nhân sang ngày/tiết/địa điểm khác (rất tiện khi bị trùng lịch học bù)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Move(int id, string? location, DateTime targetDate, int startPeriod, int endPeriod, string? returnWeekDate)
        {
            var userId = GetCurrentUserId();
            var ev = await _context.PersonalEvents.FirstOrDefaultAsync(e => e.Id == id && e.UserId == userId);
            if (ev == null) return NotFound();

            if (endPeriod < startPeriod)
            {
                (startPeriod, endPeriod) = (endPeriod, startPeriod);
            }

            ev.Location = string.IsNullOrWhiteSpace(location) ? null : location.Trim();
            ev.TargetDate = targetDate.Date;
            ev.DayOfWeek = ToVnDayOfWeek(targetDate.Date);
            ev.StartPeriod = startPeriod;
            ev.EndPeriod = endPeriod;
            ev.IsConflictWithMakeup = false;
            ev.ConflictMessage = null;

            await _context.SaveChangesAsync();
            TempData["Success"] = _lang.T($"Đã dời lịch cá nhân '{ev.Title}' sang {targetDate:dd/MM/yyyy} (Tiết {startPeriod}-{endPeriod})!", $"Moved personal event '{ev.Title}' to {targetDate:dd/MM/yyyy} (P{startPeriod}-P{endPeriod})!");
            return RedirectToAction("Index", "Schedules", new { weekDate = returnWeekDate ?? targetDate.ToString("yyyy-MM-dd") });
        }

        // Xóa lịch tự do cá nhân
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id, string? returnWeekDate)
        {
            var userId = GetCurrentUserId();
            var ev = await _context.PersonalEvents.FirstOrDefaultAsync(e => e.Id == id && e.UserId == userId);
            if (ev != null)
            {
                _context.PersonalEvents.Remove(ev);
                await _context.SaveChangesAsync();
                TempData["Success"] = _lang.T($"Đã xóa lịch cá nhân '{ev.Title}'.", $"Removed personal event '{ev.Title}'.");
            }
            return RedirectToAction("Index", "Schedules", new { weekDate = returnWeekDate });
        }

        // AI đọc ảnh chụp tin nhắn / Ctrl+V / văn bản để tự điền lịch tự do cá nhân
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ExtractFromMedia(IFormFile? mediaFile, string? messageText)
        {
            byte[]? bytes = null;
            if (mediaFile != null && mediaFile.Length > 0)
            {
                if (mediaFile.Length > 8 * 1024 * 1024)
                {
                    return Json(new AiPersonalEventExtractResult { ErrorMessage = _lang.T("File quá lớn (tối đa 8MB)!", "File too large (max 8MB)!") });
                }
                using var ms = new MemoryStream();
                await mediaFile.CopyToAsync(ms);
                bytes = ms.ToArray();
            }

            var periods = (await _context.Periods.OrderBy(p => p.PeriodNumber).ToListAsync())
                .Select(p => (p.PeriodNumber, p.PeriodName, p.TimeRange))
                .ToList();

            var result = await _mediaExtract.ExtractPersonalEventAsync(
                bytes, mediaFile?.FileName, mediaFile?.ContentType, messageText, periods);
            return Json(result);
        }
    }
}
