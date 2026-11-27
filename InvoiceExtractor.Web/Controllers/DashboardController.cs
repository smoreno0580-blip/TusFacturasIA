using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;

namespace InvoiceExtractor.Web.Controllers
{
    public class DashboardController : Controller
    {
        private readonly AppDbContext _context;
        private readonly IOpenAiService _openAiService;
        private readonly IExcelExportService _excelService;

        public DashboardController(AppDbContext context, IOpenAiService openAiService, IExcelExportService excelService)
        {
            _context = context;
            _openAiService = openAiService;
            _excelService = excelService;
        }

        public async Task<IActionResult> Index()
        {
            // Carga las facturas procesadas recientemente desde Supabase
            var invoices = await _context.Invoices
                .Include(i => i.LineItems)
                .OrderByDescending(i => i.ProcessedAt)
                .ToListAsync();

            return View(invoices);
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

            // Mapeo inicial a Entidad (Usuario id 1 por defecto para pruebas)
            var invoice = new Invoice
            {
                UserId = 1,
                SupplierName = extractedDto.SupplierName,
                SupplierTaxId = extractedDto.SupplierTaxId,
                InvoiceNumber = extractedDto.InvoiceNumber,
                IssueDate = DateTime.TryParse(extractedDto.IssueDate, out var date) ? date : DateTime.UtcNow,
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
            var invoices = await _context.Invoices.ToListAsync();
            var fileBytes = _excelService.ExportInvoicesToExcel(invoices);

            return File(fileBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Facturas_{DateTime.Now:yyyyMMdd}.xlsx");
        }
    }
}