using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InvoiceExtractor.Web.Controllers
{
    [Authorize]
    public class ClientsController : Controller
    {
        private readonly AppDbContext _context;
        private readonly ICurrentUserService _currentUser;

        public ClientsController(AppDbContext context, ICurrentUserService currentUser)
        {
            _context = context;
            _currentUser = currentUser;
        }

        [HttpGet]
        public async Task<IActionResult> Index(string? search = null)
        {
            var query = _context.Clients
                .AsNoTracking()
                .Include(c => c.Batches)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(c =>
                    c.Name.ToLower().Contains(term) ||
                    (c.TaxId != null && c.TaxId.ToLower().Contains(term)) ||
                    (c.ContactEmail != null && c.ContactEmail.ToLower().Contains(term)));
            }

            var clients = await query
                .OrderByDescending(c => c.IsActive)
                .ThenBy(c => c.Name)
                .ToListAsync();

            ViewBag.Search = search;
            return View(clients);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Client model)
        {
            model.Name = model.Name?.Trim() ?? string.Empty;
            model.TaxId = string.IsNullOrWhiteSpace(model.TaxId) ? null : model.TaxId.Trim();
            model.ContactEmail = string.IsNullOrWhiteSpace(model.ContactEmail) ? null : model.ContactEmail.Trim();
            model.Phone = string.IsNullOrWhiteSpace(model.Phone) ? null : model.Phone.Trim();
            model.Notes = string.IsNullOrWhiteSpace(model.Notes) ? null : model.Notes.Trim();

            if (string.IsNullOrWhiteSpace(model.Name))
            {
                TempData["ErrorMessage"] = "El nombre o razón social del cliente es obligatorio.";
                return RedirectToAction(nameof(Index));
            }

            model.AccountId = _currentUser.AccountId;
            model.IsActive = true;
            model.CreatedAt = DateTime.UtcNow;

            _context.Clients.Add(model);
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Cliente '{model.Name}' creado correctamente.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, Client model)
        {
            var client = await _context.Clients.FirstOrDefaultAsync(c => c.Id == id);
            if (client == null)
            {
                return NotFound();
            }

            var name = model.Name?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                TempData["ErrorMessage"] = "El nombre del cliente no puede estar vacío.";
                return RedirectToAction(nameof(Index));
            }

            client.Name = name;
            client.TaxId = string.IsNullOrWhiteSpace(model.TaxId) ? null : model.TaxId.Trim();
            client.ContactEmail = string.IsNullOrWhiteSpace(model.ContactEmail) ? null : model.ContactEmail.Trim();
            client.Phone = string.IsNullOrWhiteSpace(model.Phone) ? null : model.Phone.Trim();
            client.Notes = string.IsNullOrWhiteSpace(model.Notes) ? null : model.Notes.Trim();

            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Datos de '{client.Name}' actualizados.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleActive(int id)
        {
            var client = await _context.Clients.FirstOrDefaultAsync(c => c.Id == id);
            if (client == null)
            {
                return NotFound();
            }

            client.IsActive = !client.IsActive;
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = client.IsActive
                ? $"Cliente '{client.Name}' activado."
                : $"Cliente '{client.Name}' desactivado.";

            return RedirectToAction(nameof(Index));
        }
    }
}