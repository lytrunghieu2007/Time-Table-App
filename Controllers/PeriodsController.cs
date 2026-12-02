using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

namespace TimetableApp.Controllers
{
    [Authorize(Roles = "Admin")]
    public class PeriodsController : Controller
    {
        private readonly TimetableContext _context;
        private readonly LanguageService _lang;

        public PeriodsController(TimetableContext context, LanguageService lang)
        {
            _context = context;
            _lang = lang;
        }

        public async Task<IActionResult> Index()
        {
            var periods = await _context.Periods
                .OrderBy(p => p.PeriodNumber)
                .ToListAsync();
            return View(periods);
        }

        [HttpGet]
        public IActionResult Create() => View();

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Period period)
        {
            if (await _context.Periods.AnyAsync(p => p.PeriodNumber == period.PeriodNumber))
            {
                ModelState.AddModelError("PeriodNumber", _lang.T($"Tiết số {period.PeriodNumber} đã tồn tại!", $"Period #{period.PeriodNumber} already exists!"));
            }

            if (ModelState.IsValid)
            {
                _context.Add(period);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }
            return View(period);
        }

        [HttpGet]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();
            var period = await _context.Periods.FindAsync(id);
            if (period == null) return NotFound();
            return View(period);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, Period period)
        {
            if (id != period.PeriodId) return NotFound();

            if (await _context.Periods.AnyAsync(p => p.PeriodNumber == period.PeriodNumber && p.PeriodId != id))
            {
                ModelState.AddModelError("PeriodNumber", _lang.T($"Tiết số {period.PeriodNumber} đã tồn tại!", $"Period #{period.PeriodNumber} already exists!"));
            }

            if (ModelState.IsValid)
            {
                _context.Update(period);
                await _context.SaveChangesAsync();
                return RedirectToAction(nameof(Index));
            }
            return View(period);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var period = await _context.Periods.FindAsync(id);
            if (period != null)
            {
                _context.Periods.Remove(period);
                await _context.SaveChangesAsync();
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
