using System.Security.Claims;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InvoiceExtractor.Web.Controllers
{
    [Authorize]
    public class DashboardController : Controller
    {
        private readonly AppDbContext _context;
        private readonly IOpenAiService _openAiService;
        private readonly IExcelExportService _excelService;
        private readonly ICurrentUserService _currentUser;

        public DashboardController(
            AppDbContext context,
            IOpenAiService openAiService,
            IExcelExportService excelService,
            ICurrentUserService currentUser)
        {
            _context = context;
            _openAiService = openAiService;
            _excelService = excelService;
            _currentUser = currentUser;
        }

        public async Task<IActionResult> Index()
        {
            var accountId = _currentUser.AccountId;
            var userId = _currentUser.UserId;
            var role = User.FindFirstValue(ClaimTypes.Role) ?? UserRoles.User;
            var isAdmin = string.Equals(role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase);

            // Semana actual desde el lunes 00:00 UTC hasta domingo
            var nowUtc = DateTime.UtcNow;
            int diffFromMonday = ((int)nowUtc.DayOfWeek + 6) % 7;
            var weekStartUtc = DateTime.SpecifyKind(nowUtc.Date.AddDays(-diffFromMonday), DateTimeKind.Utc);
            var weekEndExclusiveUtc = weekStartUtc.AddDays(7);

            var batchesThisWeek = await _context.InvoiceBatches
                .AsNoTracking()
                .Where(b => b.AccountId == accountId &&
                            b.CreatedAt >= weekStartUtc &&
                            b.CreatedAt < weekEndExclusiveUtc)
                .ToListAsync();

            var userIdsInBatches = batchesThisWeek
                .Select(b => b.UserId)
                .Distinct()
                .ToList();

            var userNamesById = await _context.Users
                .AsNoTracking()
                .Where(u => userIdsInBatches.Contains(u.Id))
                .ToDictionaryAsync(
                    u => u.Id,
                    u => !string.IsNullOrWhiteSpace(u.FullName) ? u.FullName : u.Email);

            var newClientsThisWeek = await _context.Clients
                .AsNoTracking()
                .Where(c => c.AccountId == accountId &&
                            c.CreatedAt >= weekStartUtc &&
                            c.CreatedAt < weekEndExclusiveUtc)
                .Select(c => new { c.Id, c.Name })
                .ToListAsync();

            var newClientNamesSet = newClientsThisWeek
                .Select(c => c.Name.Trim().ToUpperInvariant())
                .ToHashSet();

            var allUsersThisWeek = batchesThisWeek
                .GroupBy(b => b.UserId)
                .Select(g => new WeeklyUserSummaryDto
                {
                    UserName = userNamesById.TryGetValue(g.Key, out var name) ? name : $"Usuario #{g.Key}",
                    ReportsCount = g.Count(),
                    DocsCount = g.Sum(x => x.TotalFiles)
                })
                .OrderByDescending(x => x.ReportsCount)
                .ThenByDescending(x => x.DocsCount)
                .ToList();

            // Series diarias de Lunes (0) a Domingo (6) para los gráficos de barras
            var dayLabels = new[] { "Lun", "Mar", "Mié", "Jue", "Vie", "Sáb", "Dom" };
            var dailyConsolidatedDocs = new int[7];
            var dailyNewClientDocs = new int[7];
            var myDailyDocs = new int[7];

            foreach (var b in batchesThisWeek)
            {
                int dayIndex = (b.CreatedAt.Date - weekStartUtc.Date).Days;
                if (dayIndex < 0 || dayIndex > 6) continue;

                dailyConsolidatedDocs[dayIndex] += b.TotalFiles;

                bool isNewClient = !string.IsNullOrWhiteSpace(b.ClientName) &&
                                   newClientNamesSet.Contains(b.ClientName.Trim().ToUpperInvariant());
                if (isNewClient)
                {
                    dailyNewClientDocs[dayIndex] += b.TotalFiles;
                }

                if (b.UserId == userId)
                {
                    myDailyDocs[dayIndex] += b.TotalFiles;
                }
            }

            var vm = new WeeklyDashboardViewModel
            {
                IsAdmin = isAdmin,
                WeekStartUtc = weekStartUtc,
                WeeklyReportsCount = batchesThisWeek.Count,
                WeeklyDocsConsolidated = batchesThisWeek.Sum(b => b.TotalFiles),
                NewClientsCountThisWeek = newClientsThisWeek.Count,
                DocsForNewClientsThisWeek = dailyNewClientDocs.Sum(),
                MyWeeklyDocsCount = batchesThisWeek
                    .Where(b => b.UserId == userId)
                    .Sum(b => b.TotalFiles),
                MyWeeklyReportsCount = batchesThisWeek
                    .Count(b => b.UserId == userId),
                TopUsersThisWeek = allUsersThisWeek.Take(3).ToList(),
                AllUsersThisWeek = allUsersThisWeek,
                WeekDayLabels = dayLabels,
                DailyConsolidatedDocs = dailyConsolidatedDocs,
                DailyNewClientDocs = dailyNewClientDocs,
                MyDailyDocs = myDailyDocs
            };

            return View(vm);
        }

        [HttpPost]
        public async Task<IActionResult> UploadInvoice(IFormFile file)
        {
            if (file == null || file.Length == 0)
                return BadRequest(new { success = false, message = "Selecciona un archivo válido." });

            using var stream = file.OpenReadStream();
            var extractedDto = await _openAiService.ExtractInvoiceDataAsync(stream, file.ContentType);

            if (extractedDto == null)
                return StatusCode(500, new { success = false, message = "Error al procesar la factura con OpenAI." });

            var invoice = new Invoice
            {
                UserId = _currentUser.UserId > 0 ? _currentUser.UserId : 1,
                AccountId = _currentUser.AccountId,
                SupplierName = extractedDto.SupplierName,
                SupplierTaxId = extractedDto.SupplierTaxId,
                InvoiceNumber = extractedDto.InvoiceNumber,
                IssueDate = DateTime.TryParse(extractedDto.IssueDate, out var date)
                    ? DateTime.SpecifyKind(date.Date, DateTimeKind.Utc)
                    : DateTime.UtcNow,
                Subtotal = extractedDto.Subtotal,
                TaxAmount = extractedDto.TaxAmount,
                TotalAmount = extractedDto.TotalAmount,
                Currency = extractedDto.Currency,
                OriginalFileName = file.FileName,
                ProcessedAt = DateTime.UtcNow
            };

            _context.Invoices.Add(invoice);
            await _context.SaveChangesAsync();

            return Json(new { success = true, invoiceId = invoice.Id, data = extractedDto });
        }

        [HttpGet]
        public async Task<IActionResult> ExportToExcel()
        {
            var accountId = _currentUser.AccountId;
            var invoices = await _context.Invoices
                .Where(i => i.AccountId == accountId)
                .ToListAsync();

            var fileBytes = _excelService.ExportInvoicesToExcel(invoices);

            return File(
                fileBytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"Facturas_{DateTime.Now:yyyyMMdd}.xlsx");
        }
    }

    public class WeeklyDashboardViewModel
    {
        public bool IsAdmin { get; set; }
        public DateTime WeekStartUtc { get; set; }

        // KPIs Admin
        public int WeeklyReportsCount { get; set; }
        public int WeeklyDocsConsolidated { get; set; }
        public int NewClientsCountThisWeek { get; set; }
        public int DocsForNewClientsThisWeek { get; set; }
        public List<WeeklyUserSummaryDto> TopUsersThisWeek { get; set; } = new();
        public List<WeeklyUserSummaryDto> AllUsersThisWeek { get; set; } = new();

        // KPIs User
        public int MyWeeklyDocsCount { get; set; }
        public int MyWeeklyReportsCount { get; set; }

        // Series diarias para gráficos de barras (Lun - Dom)
        public string[] WeekDayLabels { get; set; } = Array.Empty<string>();
        public int[] DailyConsolidatedDocs { get; set; } = Array.Empty<int>();
        public int[] DailyNewClientDocs { get; set; } = Array.Empty<int>();
        public int[] MyDailyDocs { get; set; } = Array.Empty<int>();
    }

    public class WeeklyUserSummaryDto
    {
        public string UserName { get; set; } = string.Empty;
        public int ReportsCount { get; set; }
        public int DocsCount { get; set; }
    }
}