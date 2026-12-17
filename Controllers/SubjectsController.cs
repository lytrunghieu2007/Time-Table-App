using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TimetableApp.Data;
using TimetableApp.Models;

public class SubjectsController : Controller
{
    private readonly TimetableContext _context;

    public SubjectsController(TimetableContext context)
    {
        _context = context;
    }

    // GET: SUBJECTS (Hiển thị danh sách môn học kèm các Giảng viên phụ trách)
    public async Task<IActionResult> Index()
    {
        var subjects = await _context.Subjects
            .Include(s => s.TeacherSubjects)
                .ThenInclude(ts => ts.Teacher)
            .OrderBy(s => s.SubjectName)
            .ToListAsync();

        return View(subjects);
    }

    // GET: SUBJECTS/Details/5
    public async Task<IActionResult> Details(int? id)
    {
        if (id == null) return NotFound();

        var subject = await _context.Subjects
            .Include(s => s.TeacherSubjects)
                .ThenInclude(ts => ts.Teacher)
            .FirstOrDefaultAsync(m => m.SubjectId == id);

        if (subject == null) return NotFound();

        return View(subject);
    }

    // GET: SUBJECTS/Create
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create()
    {
        ViewBag.AllTeachers = await _context.Teachers.OrderBy(t => t.FullName).ToListAsync();
        return View();
    }

    // POST: SUBJECTS/Create
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create([Bind("SubjectId,SubjectCode,SubjectName,Credits")] Subject subject, List<int>? selectedTeacherIds)
    {
        if (ModelState.IsValid)
        {
            _context.Add(subject);
            await _context.SaveChangesAsync();

            if (selectedTeacherIds != null && selectedTeacherIds.Any())
            {
                foreach (var tid in selectedTeacherIds.Distinct())
                {
                    _context.TeacherSubjects.Add(new TeacherSubject
                    {
                        SubjectId = subject.SubjectId,
                        TeacherId = tid
                    });
                }
                await _context.SaveChangesAsync();
            }

            return RedirectToAction(nameof(Index));
        }

        ViewBag.AllTeachers = await _context.Teachers.OrderBy(t => t.FullName).ToListAsync();
        ViewBag.SelectedTeacherIds = selectedTeacherIds ?? new List<int>();
        return View(subject);
    }

    // GET: SUBJECTS/Edit/5
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Edit(int? id)
    {
        if (id == null) return NotFound();

        var subject = await _context.Subjects
            .Include(s => s.TeacherSubjects)
            .FirstOrDefaultAsync(s => s.SubjectId == id);

        if (subject == null) return NotFound();

        ViewBag.AllTeachers = await _context.Teachers.OrderBy(t => t.FullName).ToListAsync();
        ViewBag.SelectedTeacherIds = subject.TeacherSubjects.Select(ts => ts.TeacherId).ToList();
        return View(subject);
    }

    // POST: SUBJECTS/Edit/5
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Edit(int? subjectid, [Bind("SubjectId,SubjectCode,SubjectName,Credits")] Subject subject, List<int>? selectedTeacherIds)
    {
        if (subjectid != subject.SubjectId) return NotFound();

        if (ModelState.IsValid)
        {
            try
            {
                _context.Update(subject);

                // Cập nhật lại danh sách giảng viên phụ trách môn học này
                var oldLinks = await _context.TeacherSubjects
                    .Where(ts => ts.SubjectId == subject.SubjectId)
                    .ToListAsync();
                _context.TeacherSubjects.RemoveRange(oldLinks);

                if (selectedTeacherIds != null)
                {
                    foreach (var tid in selectedTeacherIds.Distinct())
                    {
                        _context.TeacherSubjects.Add(new TeacherSubject
                        {
                            SubjectId = subject.SubjectId,
                            TeacherId = tid
                        });
                    }
                }

                await _context.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!SubjectExists(subject.SubjectId)) return NotFound();
                throw;
            }
            return RedirectToAction(nameof(Index));
        }

        ViewBag.AllTeachers = await _context.Teachers.OrderBy(t => t.FullName).ToListAsync();
        ViewBag.SelectedTeacherIds = selectedTeacherIds ?? new List<int>();
        return View(subject);
    }

    // GET: SUBJECTS/Delete/5
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(int? id)
    {
        if (id == null) return NotFound();

        var subject = await _context.Subjects.FirstOrDefaultAsync(m => m.SubjectId == id);
        if (subject == null) return NotFound();

        return View(subject);
    }

    // POST: SUBJECTS/Delete/5
    [HttpPost, ActionName("Delete")]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeleteConfirmed(int? id)
    {
        var subject = await _context.Subjects.FindAsync(id);
        if (subject != null)
        {
            _context.Subjects.Remove(subject);
        }

        await _context.SaveChangesAsync();
        return RedirectToAction(nameof(Index));
    }

    private bool SubjectExists(int? id)
    {
        return _context.Subjects.Any(e => e.SubjectId == id);
    }
}
