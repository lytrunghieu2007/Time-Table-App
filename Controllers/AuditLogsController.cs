using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TimetableApp.Data;

namespace TimetableApp.Controllers
{
    [Authorize(Roles = "Admin")]
    public class AuditLogsController : Controller
    {
        private readonly TimetableContext _context;

        public AuditLogsController(TimetableContext context)
        {
            _context = context;
        }

        public async Task<IActionResult> Index(string? q, string? entityType, string? actionFilter)
        {
            var query = _context.AuditLogs.AsQueryable();

            if (!string.IsNullOrWhiteSpace(entityType))
            {
                query = query.Where(a => a.EntityType == entityType);
            }
            if (!string.IsNullOrWhiteSpace(actionFilter))
            {
                query = query.Where(a => a.Action == actionFilter);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim().ToLower();
                query = query.Where(a =>
                    a.Username.ToLower().Contains(term) ||
                    a.Details.ToLower().Contains(term) ||
                    a.Action.ToLower().Contains(term) ||
                    a.EntityType.ToLower().Contains(term));
            }

            var logs = await query
                .OrderByDescending(a => a.CreatedAt)
                .ThenByDescending(a => a.Id)
                .Take(200)
                .ToListAsync();

            ViewBag.Query = q;
            ViewBag.EntityType = entityType;
            ViewBag.ActionFilter = actionFilter;
            ViewBag.EntityTypes = await _context.AuditLogs.Select(a => a.EntityType).Distinct().OrderBy(x => x).ToListAsync();
            ViewBag.Actions = await _context.AuditLogs.Select(a => a.Action).Distinct().OrderBy(x => x).ToListAsync();

            return View(logs);
        }
    }
}
