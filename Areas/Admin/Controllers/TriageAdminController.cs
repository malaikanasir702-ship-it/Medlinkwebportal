using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MedLinkPortal.Models;
using System.Threading.Tasks;

namespace MedLinkPortal.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize(Roles = "Admin")]
    public class TriageAdminController : Controller
    {
        private readonly ApplicationDbContext _context;

        public TriageAdminController(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<IActionResult> Index()
        {
            var requests = await _context.TriageRequests
                .OrderByDescending(t => t.CreatedAt)
                .Take(500)
                .ToListAsync();
            return View(requests);
        }

        public async Task<IActionResult> Sessions()
        {
            var sessions = await _context.TriageSessions
                .Include(s => s.TriageRequest)
                .OrderByDescending(s => s.CreatedAt)
                .Take(500)
                .ToListAsync();
            return View(sessions);
        }
    }
}
