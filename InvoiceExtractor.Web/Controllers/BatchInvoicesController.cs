using DocumentFormat.OpenXml.Spreadsheet;
using InvoiceExtractor.Core.DTOs;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using InvoiceExtractor.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace InvoiceExtractor.Web.Controllers
{
    [Authorize(Roles = $"{UserRoles.User},{UserRoles.Admin}")]
    public class BatchInvoicesController : Controller
    {
        private const int DefaultMaxFilesPerBatch = 100;

        private static readonly HashSet<string> AllowedRetryExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".png", ".jpg", ".jpeg", ".webp"
        };

        private readonly AppDbContext _context;
        private readonly BatchInvoiceService _batchService;
        private readonly SubscriptionQuotaService _quotaService;
        private readonly IOpenAiService _extractorService;
        private readonly IExcelExportService _excelExportService;
        private readonly ICurrentUserService _currentUser;
        private readonly BatchObservationService _observationService;
        private readonly IConfiguration _configuration;

        public BatchInvoicesController(
            AppDbContext context,
            BatchInvoiceService batchService,
            SubscriptionQuotaService quotaService,
            IOpenAiService extractorService,
            IExcelExportService excelExportService,
            ICurrentUserService currentUser,
            BatchObservationService observationService,
            IConfiguration configuration)
        {
            _context = context;
            _batchService = batchService;
            _quotaService = quotaService;
            _extractorService = extractorService;
            _excelExportService = excelExportService;
            _currentUser = currentUser;
            _observationService = observationService;
            _configuration = configuration;
        }

        private int GetMaxFilesPerBatch()
        {
            var configured = _configuration.GetValue<int?>("BatchProcessing:MaxFilesPerBatch");
            return configured.HasValue && configured.Value > 0
                ? configured.Value
                : DefaultMaxFilesPerBatch;
        }

        [HttpGet]
        public async Task<IActionResult> Index(int? clientId = null, string? clientName = null, DateTime? batchDate = null)
        {
            var clients = await _context.Clients
                .AsNoTracking()
                .OrderByDescending(c => c.IsActive)
                .ThenBy(c => c.Name)
                .ToListAsync();

            var query = _context.InvoiceBatches
                .Include(b => b.Client)
                .Include(b => b.Exceptions)
                .AsQueryable();

            if (clientId.HasValue && clientId.Value > 0)
            {
                query = query.Where(b => b.ClientId == clientId.Value);
            }

            if (!string.IsNullOrWhiteSpace(clientName))
            {
                var term = clientName.Trim().ToLower();
                query = query.Where(b =>
                    b.ClientName.ToLower().Contains(term) ||
                    (b.Client != null && b.Client.Name.ToLower().Contains(term)));
            }

            if (batchDate.HasValue)
            {
                var startUtc = DateTime.SpecifyKind(batchDate.Value.Date, DateTimeKind.Utc);
                var endUtc = startUtc.AddDays(1);
                query = query.Where(b => b.BatchDate >= startUtc && b.BatchDate < endUtc);
            }

            var batches = await query
                .OrderByDescending(b => b.CreatedAt)
                .ToListAsync();

            var isSuperAdmin = await IsCurrentUserSuperAdminAsync();
            var quota = await _quotaService.GetCurrentAccountQuotaAsync();

            ViewBag.Clients = clients;
            ViewBag.SelectedClientId = clientId;
            ViewBag.ClientFilter = clientName;
            ViewBag.DateFilter = batchDate?.ToString("yyyy-MM-dd");
            ViewBag.IsAdmin = _currentUser.IsAdmin;
            ViewBag.Role = _currentUser.Role;
            ViewBag.CanViewCostTelemetry = isSuperAdmin;
            ViewBag.Quota = quota;

            return View(batches);
        }

        [HttpGet]
        public async Task<IActionResult> Upload(int? clientId = null)
        {
            ViewBag.Clients = await _context.Clients
                .AsNoTracking()
                .Where(c => c.IsActive)
                .OrderBy(c => c.Name)
                .ToListAsync();
            ViewBag.SelectedClientId = clientId;
            ViewData["DefaultBatchDate"] = DateTime.UtcNow.ToString("yyyy-MM-dd");
            ViewBag.Quota = await _quotaService.GetCurrentAccountQuotaAsync();
            ViewBag.MaxFilesPerBatch = GetMaxFilesPerBatch();
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Upload(
            int? clientId,
            string? clientName,
            DateTime batchDate,
            List<IFormFile> files)
        {
            var maxFilesPerBatch = GetMaxFilesPerBatch();
            ViewBag.MaxFilesPerBatch = maxFilesPerBatch;
            ViewBag.Quota = await _quotaService.GetCurrentAccountQuotaAsync();
            ViewBag.Clients = await _context.Clients
                .AsNoTracking()
                .Where(c => c.IsActive)
                .OrderBy(c => c.Name)
                .ToListAsync();
            ViewBag.SelectedClientId = clientId;

            Client? selectedClient = null;
            if (clientId.HasValue && clientId.Value > 0)
            {
                selectedClient = await _context.Clients
                    .FirstOrDefaultAsync(c => c.Id == clientId.Value);

                if (selectedClient is null)
                {
                    ModelState.AddModelError(nameof(clientId), "El cliente seleccionado no existe o no pertenece a tu cuenta.");
                }
            }

            var resolvedClientName = selectedClient?.Name ?? clientName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(resolvedClientName))
            {
                ModelState.AddModelError(nameof(clientId), "Debe seleccionar un cliente o indicar el nombre del cliente.");
            }

            var validFiles = files?.Where(f => f.Length > 0).ToList() ?? new List<IFormFile>();
            if (!validFiles.Any())
            {
                ModelState.AddModelError(nameof(files), "Debe seleccionar una carpeta con archivos PDF o imágenes.");
            }
            else if (validFiles.Count > maxFilesPerBatch)
            {
                ModelState.AddModelError(
                    nameof(files),
                    $"Se seleccionaron {validFiles.Count} archivos y el tope máximo permitido por lote es de {maxFilesPerBatch}. Divide la carpeta en lotes menores.");
            }

            if (!ModelState.IsValid)
            {
                ViewData["DefaultBatchDate"] = batchDate == default
                    ? DateTime.UtcNow.ToString("yyyy-MM-dd")
                    : batchDate.ToString("yyyy-MM-dd");
                return View();
            }

            var (allowed, errorMessage, requiresUpgrade, updatedQuota) =
                await _quotaService.ValidateBatchQuotaAsync(validFiles.Count);

            ViewBag.Quota = updatedQuota;

            if (!allowed)
            {
                ViewBag.RequiresUpgrade = requiresUpgrade;
                ModelState.AddModelError(string.Empty, errorMessage);
                ViewData["DefaultBatchDate"] = batchDate == default
                    ? DateTime.UtcNow.ToString("yyyy-MM-dd")
                    : batchDate.ToString("yyyy-MM-dd");
                return View();
            }

            var result = await _batchService.ProcessFolderBatchAsync(resolvedClientName, batchDate, validFiles);

            if (result.BatchId > 0)
            {
                var createdBatch = await _context.InvoiceBatches
                    .FirstOrDefaultAsync(b => b.Id == result.BatchId);

                if (createdBatch is not null)
                {
                    if (selectedClient is not null)
                    {
                        createdBatch.ClientId = selectedClient.Id;
                        createdBatch.ClientName = selectedClient.Name;
                        await _context.SaveChangesAsync();
                    }

                    var accountId = _currentUser.AccountId > 0
                        ? _currentUser.AccountId
                        : (createdBatch.AccountId ?? 0);

                    await EnrichMissingTaxIdsFromHistoryAsync(accountId, createdBatch.Id);
                }
            }

            var isSuperAdmin = await IsCurrentUserSuperAdminAsync();
            result.CanViewCostTelemetry = isSuperAdmin;
            if (!isSuperAdmin)
            {
                result.EstimatedCostUsd = 0m;
                result.ActualCostUsd = 0m;
            }

            return View("Result", result);
        }

        [HttpGet]
        public async Task<IActionResult> Details(int id)
        {
            // HasQueryFilter garantiza que solo se pueda consultar un lote de la propia cuenta madre
            var batch = await _context.InvoiceBatches
                .Include(b => b.Client)
                .Include(b => b.Invoices)
                    .ThenInclude(i => i.LineItems)
                .Include(b => b.Exceptions)
                .FirstOrDefaultAsync(b => b.Id == id);

            if (batch is null)
                return NotFound();

            var accountId = _currentUser.AccountId > 0
                ? _currentUser.AccountId
                : (batch.AccountId ?? 0);

            var observations = await _observationService.EvaluateBatchAsync(
                accountId,
                batch.Id,
                batch.Invoices.ToList(),
                batch.BatchDate);

            ViewBag.BatchObservations = observations;
            ViewBag.ObservationsCount = observations.Count;
            ViewBag.CanViewCostTelemetry = await IsCurrentUserSuperAdminAsync();

            return View(batch);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RetryException(int batchId, int exceptionId, IFormFile? replacementFile)
        {
            var batch = await _context.InvoiceBatches
                .Include(b => b.Exceptions)
                .FirstOrDefaultAsync(b => b.Id == batchId);

            if (batch is null)
                return NotFound();

            var exItem = batch.Exceptions.FirstOrDefault(e => e.Id == exceptionId);
            if (exItem is null)
            {
                TempData["ErrorMessage"] = "La excepción indicada ya no existe en este lote.";
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            if (replacementFile is null || replacementFile.Length <= 0)
            {
                TempData["ErrorMessage"] = $"Adjunta un archivo válido (.pdf, .png, .jpg, .jpeg, .webp) para reintentar '{exItem.FileName}'.";
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            var ext = Path.GetExtension(replacementFile.FileName);
            if (!AllowedRetryExtensions.Contains(ext))
            {
                TempData["ErrorMessage"] = "Formato de archivo no soportado. Usa PDF o imágenes (PNG, JPG, JPEG, WEBP).";
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            var (allowed, errorMessage, _, _) = await _quotaService.ValidateBatchQuotaAsync(1);
            if (!allowed)
            {
                TempData["ErrorMessage"] = errorMessage;
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            var quotaBefore = await _quotaService.GetCurrentAccountQuotaAsync();
            int monthlyLimit = quotaBefore?.MonthlyLimit ?? 0;
            int usedThisMonth = quotaBefore?.UsedThisMonth ?? 0;
            int remainingMonthly = monthlyLimit - usedThisMonth;
            if (remainingMonthly < 0) remainingMonthly = 0;
            bool willConsumeExtraCredit = remainingMonthly < 1;

            var cleanFileName = Path.GetFileName(replacementFile.FileName);
            var contentType = ResolveContentType(cleanFileName, replacementFile.ContentType);

            dynamic? dto;
            try
            {
                await using var stream = replacementFile.OpenReadStream();
                dto = await _extractorService.ExtractInvoiceDataAsync(stream, contentType);
            }
            catch (Exception ex)
            {
                var shortReason = ex.Message.Length > 420 ? ex.Message[..420] : ex.Message;
                exItem.Reason = $"Reintento fallido: {shortReason}";
                await _context.SaveChangesAsync();

                TempData["ErrorMessage"] = $"El reintento de '{cleanFileName}' volvió a fallar.";
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            if (dto is null || (string.IsNullOrWhiteSpace((string?)dto.InvoiceNumber) && (decimal)(dto.TotalAmount ?? 0m) <= 0))
            {
                exItem.Reason = "Reintento sin datos válidos o documento ilegible.";
                await _context.SaveChangesAsync();

                TempData["ErrorMessage"] = $"No se pudo extraer información válida de '{cleanFileName}'.";
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            var accountId = _currentUser.AccountId > 0
                ? _currentUser.AccountId
                : (batch.AccountId ?? 0);

            string rawSupplierName = (string?)dto.SupplierName ?? string.Empty;
            string rawSupplierTaxId = (string?)dto.SupplierTaxId ?? string.Empty;
            string rawInvoiceNumber = (string?)dto.InvoiceNumber ?? string.Empty;
            string? rawIssueDate = (string?)dto.IssueDate;
            decimal rawSubtotal = (decimal)(dto.Subtotal ?? 0m);
            decimal rawTaxAmount = (decimal)(dto.TaxAmount ?? 0m);
            decimal rawTotalAmount = (decimal)(dto.TotalAmount ?? 0m);
            string rawCurrency = (string?)dto.Currency ?? "USD";

            var invoice = new Invoice
            {
                AccountId = accountId,
                BatchId = batch.Id,
                UserId = _currentUser.UserId,
                OriginalFileName = cleanFileName,
                SupplierName = string.IsNullOrWhiteSpace(rawSupplierName)
                    ? "Proveedor no identificado"
                    : rawSupplierName.Trim(),
                SupplierTaxId = rawSupplierTaxId.Trim(),
                InvoiceNumber = rawInvoiceNumber.Trim(),
                IssueDate = ParseIssueDateUtc(rawIssueDate),
                Subtotal = rawSubtotal,
                TaxAmount = rawTaxAmount,
                TotalAmount = rawTotalAmount,
                Currency = string.IsNullOrWhiteSpace(rawCurrency) ? "USD" : rawCurrency.Trim(),
                ProcessedAt = DateTime.UtcNow,
                LineItems = new List<InvoiceItem>()
            };

            try
            {
                if (dto.LineItems != null)
                {
                    foreach (var item in dto.LineItems)
                    {
                        string desc = (string?)item.Description ?? "Ítem";
                        decimal qty = (decimal)(item.Quantity ?? 0m);
                        decimal unitPrice = (decimal)(item.UnitPrice ?? 0m);
                        decimal lineTotal = (decimal)(item.Total ?? 0m);

                        invoice.LineItems.Add(new InvoiceItem
                        {
                            Description = string.IsNullOrWhiteSpace(desc) ? "Ítem" : desc.Trim(),
                            Quantity = qty,
                            UnitPrice = unitPrice,
                            Total = lineTotal
                        });
                    }
                }
            }
            catch
            {
                // Si el DTO no expone LineItems en el mismo formato, se conserva la factura sin ítems
            }

            _context.Invoices.Add(invoice);
            _context.InvoiceBatchExceptions.Remove(exItem);

            batch.SuccessCount += 1;
            batch.FailedCount = Math.Max(0, batch.FailedCount - 1);

            if (willConsumeExtraCredit && accountId > 0)
            {
                var creditRecord = await _context.AccountDocumentCredits
                    .IgnoreQueryFilters()
                    .FirstOrDefaultAsync(c => c.AccountId == accountId);

                if (creditRecord is not null && creditRecord.Balance > 0)
                {
                    creditRecord.Balance -= 1;
                    creditRecord.UpdatedAt = DateTime.UtcNow;
                }
            }

            await _context.SaveChangesAsync();
            await EnrichMissingTaxIdsFromHistoryAsync(accountId, batch.Id);

            TempData["SuccessMessage"] = $"Excepción resuelta: '{cleanFileName}' se procesó y agregó al lote #{batch.Id}.";
            return RedirectToAction(nameof(Details), new { id = batchId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateInvoice(
            int batchId,
            int invoiceId,
            string? supplierName,
            string? supplierTaxId,
            string? invoiceNumber,
            DateTime? issueDate,
            decimal subtotal,
            decimal taxAmount,
            decimal totalAmount,
            string? currency)
        {
            var invoice = await _context.Invoices
                .FirstOrDefaultAsync(i => i.Id == invoiceId && i.BatchId == batchId);

            if (invoice is null)
            {
                TempData["ErrorMessage"] = "La factura seleccionada no existe en este lote.";
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            invoice.SupplierName = string.IsNullOrWhiteSpace(supplierName)
                ? invoice.SupplierName
                : supplierName.Trim();
            invoice.SupplierTaxId = supplierTaxId?.Trim() ?? string.Empty;
            invoice.InvoiceNumber = invoiceNumber?.Trim() ?? string.Empty;

            if (issueDate.HasValue && issueDate.Value != default)
            {
                invoice.IssueDate = DateTime.SpecifyKind(issueDate.Value.Date, DateTimeKind.Utc);
            }

            invoice.Subtotal = subtotal;
            invoice.TaxAmount = taxAmount;
            invoice.TotalAmount = totalAmount;
            invoice.Currency = string.IsNullOrWhiteSpace(currency) ? "USD" : currency.Trim().ToUpperInvariant();

            // Si el contador completó el RUC/NIT, lo propagamos a facturas del mismo lote con el mismo proveedor sin RUC/NIT
            if (!string.IsNullOrWhiteSpace(invoice.SupplierTaxId) && !string.IsNullOrWhiteSpace(invoice.SupplierName))
            {
                var supplierNorm = invoice.SupplierName.Trim();
                var siblingInvoices = await _context.Invoices
                    .Where(i => i.BatchId == batchId &&
                                i.Id != invoice.Id &&
                                (i.SupplierTaxId == null || i.SupplierTaxId == "") &&
                                i.SupplierName == supplierNorm)
                    .ToListAsync();

                foreach (var sibling in siblingInvoices)
                {
                    sibling.SupplierTaxId = invoice.SupplierTaxId;
                }
            }

            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Factura #{invoice.Id} actualizada correctamente.";
            return RedirectToAction(nameof(Details), new { id = batchId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DismissException(int batchId, int exceptionId)
        {
            var batch = await _context.InvoiceBatches
                .Include(b => b.Exceptions)
                .FirstOrDefaultAsync(b => b.Id == batchId);

            if (batch is null)
                return NotFound();

            var exItem = batch.Exceptions.FirstOrDefault(e => e.Id == exceptionId);
            if (exItem is null)
            {
                TempData["ErrorMessage"] = "La excepción ya fue eliminada o resuelta.";
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            _context.InvoiceBatchExceptions.Remove(exItem);
            batch.FailedCount = Math.Max(0, batch.FailedCount - 1);

            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Excepción de '{exItem.FileName}' descartada del lote #{batch.Id}.";
            return RedirectToAction(nameof(Details), new { id = batchId });
        }

        [HttpGet]
        public async Task<IActionResult> Observations(int id, string? severity = null, string? code = null)
        {
            var batch = await _context.InvoiceBatches
                .Include(b => b.Client)
                .Include(b => b.Invoices)
                .FirstOrDefaultAsync(b => b.Id == id);

            if (batch is null)
                return NotFound();

            var accountId = _currentUser.AccountId > 0
                ? _currentUser.AccountId
                : (batch.AccountId ?? 0);

            var allObservations = await _observationService.EvaluateBatchAsync(
                accountId,
                batch.Id,
                batch.Invoices.ToList(),
                batch.BatchDate);

            if (!string.IsNullOrWhiteSpace(severity))
            {
                var sevNorm = severity.Trim().ToUpperInvariant();
                allObservations = allObservations
                    .Where(o => string.Equals(o.Severity, sevNorm, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            if (!string.IsNullOrWhiteSpace(code))
            {
                var codeNorm = code.Trim().ToUpperInvariant();
                allObservations = allObservations
                    .Where(o => string.Equals(o.Code, codeNorm, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            ViewBag.Batch = batch;
            ViewBag.SelectedSeverity = severity;
            ViewBag.SelectedCode = code;

            return View(allObservations);
        }

        [HttpGet]
        public async Task<IActionResult> ExportBatchExcel(int id)
        {
            var batch = await _context.InvoiceBatches
                .Include(b => b.Client)
                .Include(b => b.Invoices)
                    .ThenInclude(i => i.LineItems)
                .Include(b => b.Exceptions)
                .FirstOrDefaultAsync(b => b.Id == id);

            if (batch is null)
                return NotFound();

            var fileBytes = _excelExportService.ExportInvoicesToExcel(batch.Invoices.ToList());
            var displayClient = batch.Client?.Name ?? batch.ClientName;
            var safeClient = string.Concat(displayClient.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
            var fileName = $"Informe_{safeClient}_Lote_{batch.Id}_{batch.BatchDate:yyyyMMdd}.xlsx";

            return File(
                fileBytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName);
        }

        [HttpGet]
        public async Task<IActionResult> ExportMonthlyClientExcel(int clientId, int? year = null, int? month = null)
        {
            if (clientId <= 0)
            {
                TempData["ErrorMessage"] = "Selecciona un cliente válido para descargar el consolidado mensual.";
                return RedirectToAction(nameof(Index));
            }

            var client = await _context.Clients
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == clientId);

            if (client is null)
                return NotFound();

            var nowUtc = DateTime.UtcNow;
            int targetYear = year ?? nowUtc.Year;
            int targetMonth = month ?? nowUtc.Month;

            if (targetMonth < 1 || targetMonth > 12)
                targetMonth = nowUtc.Month;

            var startUtc = new DateTime(targetYear, targetMonth, 1, 0, 0, 0, DateTimeKind.Utc);
            var endUtc = startUtc.AddMonths(1);

            var batches = await _context.InvoiceBatches
                .Include(b => b.Client)
                .Include(b => b.Invoices)
                    .ThenInclude(i => i.LineItems)
                .Include(b => b.Exceptions)
                .Where(b =>
                    (b.ClientId == client.Id || (b.ClientId == null && b.ClientName == client.Name)) &&
                    b.BatchDate >= startUtc &&
                    b.BatchDate < endUtc)
                .OrderBy(b => b.BatchDate)
                .ThenBy(b => b.Id)
                .ToListAsync();

            var fileBytes = _excelExportService.ExportMonthlyClientConsolidatedToExcel(
                client.Name,
                targetYear,
                targetMonth,
                batches);

            var safeClient = string.Concat(client.Name.Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
            var fileName = $"Consolidado_{safeClient}_{targetYear}_{targetMonth:00}.xlsx";

            return File(
                fileBytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddManualInvoice(
    int batchId,
    string? supplierName,
    string? supplierTaxId,
    string? invoiceNumber,
    DateTime? issueDate,
    decimal subtotal,
    decimal taxAmount,
    decimal totalAmount,
    string? currency,
    string? referenceNote)
        {
            var batch = await _context.InvoiceBatches
                .FirstOrDefaultAsync(b => b.Id == batchId);

            if (batch is null)
                return NotFound();

            if (string.IsNullOrWhiteSpace(supplierName))
            {
                TempData["ErrorMessage"] = "Debes indicar el nombre del proveedor para registrar la factura manual.";
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            if (totalAmount == 0 && subtotal == 0)
            {
                TempData["ErrorMessage"] = "Ingresa al menos el subtotal o el monto total de la factura manual.";
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            var accountId = _currentUser.AccountId > 0
                ? _currentUser.AccountId
                : (batch.AccountId ?? 0);

            var resolvedTotal = totalAmount != 0 ? totalAmount : (subtotal + taxAmount);
            var resolvedIssueDate = (issueDate.HasValue && issueDate.Value != default)
                ? DateTime.SpecifyKind(issueDate.Value.Date, DateTimeKind.Utc)
                : DateTime.SpecifyKind(batch.BatchDate.Date, DateTimeKind.Utc);

            var manualLabel = string.IsNullOrWhiteSpace(referenceNote)
                ? "Ingreso manual (papel)"
                : $"Manual: {referenceNote.Trim()}";

            var invoice = new Invoice
            {
                AccountId = accountId,
                BatchId = batch.Id,
                UserId = _currentUser.UserId,
                OriginalFileName = manualLabel,
                SupplierName = supplierName.Trim(),
                SupplierTaxId = supplierTaxId?.Trim() ?? string.Empty,
                InvoiceNumber = invoiceNumber?.Trim() ?? string.Empty,
                IssueDate = resolvedIssueDate,
                Subtotal = subtotal,
                TaxAmount = taxAmount,
                TotalAmount = resolvedTotal,
                Currency = string.IsNullOrWhiteSpace(currency) ? "USD" : currency.Trim().ToUpperInvariant(),
                ProcessedAt = DateTime.UtcNow,
                LineItems = new List<InvoiceItem>()
            };

            _context.Invoices.Add(invoice);
            batch.TotalFiles += 1;
            batch.SuccessCount += 1;

            await _context.SaveChangesAsync();
            await EnrichMissingTaxIdsFromHistoryAsync(accountId, batch.Id);

            TempData["SuccessMessage"] = $"Factura manual de '{invoice.SupplierName}' agregada al lote #{batch.Id}.";
            return RedirectToAction(nameof(Details), new { id = batchId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteInvoice(int batchId, int invoiceId)
        {
            var batch = await _context.InvoiceBatches
                .FirstOrDefaultAsync(b => b.Id == batchId);

            if (batch is null)
                return NotFound();

            var invoice = await _context.Invoices
                .Include(i => i.LineItems)
                .FirstOrDefaultAsync(i => i.Id == invoiceId && i.BatchId == batchId);

            if (invoice is null)
            {
                TempData["ErrorMessage"] = "La factura seleccionada no existe en este lote.";
                return RedirectToAction(nameof(Details), new { id = batchId });
            }

            if (invoice.LineItems.Any())
            {
                _context.InvoiceItems.RemoveRange(invoice.LineItems);
            }

            _context.Invoices.Remove(invoice);
            batch.SuccessCount = Math.Max(0, batch.SuccessCount - 1);
            batch.TotalFiles = Math.Max(0, batch.TotalFiles - 1);

            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Factura #{invoice.Id} ({invoice.SupplierName}) eliminada del lote #{batch.Id}.";
            return RedirectToAction(nameof(Details), new { id = batchId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateManualBatch(int? clientId, string? clientName, DateTime? batchDate, string? folderName)
        {
            Client? selectedClient = null;
            if (clientId.HasValue && clientId.Value > 0)
            {
                selectedClient = await _context.Clients
                    .FirstOrDefaultAsync(c => c.Id == clientId.Value);

                if (selectedClient is null)
                {
                    TempData["ErrorMessage"] = "El cliente seleccionado no existe o no pertenece a tu cuenta.";
                    return RedirectToAction(nameof(Index));
                }
            }
            var quota = await _quotaService.GetCurrentAccountQuotaAsync();
            int extraPack = Math.Max(0, quota?.ExtraCreditsBalance ?? 0);
            int monthlyRem = Math.Max(0, (quota?.MonthlyLimit ?? 0) - (quota?.UsedThisMonth ?? 0));
            int availableDocs = quota?.TotalAvailable ?? (monthlyRem + extraPack);
            var userId = _currentUser.UserId;

            if (availableDocs <= 0)
            {
                TempData["ErrorMessage"] = "No tienes documentos disponibles ni un paquete activo para crear lotes manuales.";
                return RedirectToAction(nameof(Index));
            }
            var resolvedClientName = selectedClient?.Name ?? clientName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(resolvedClientName))
            {
                TempData["ErrorMessage"] = "Debes seleccionar un cliente o indicar su nombre para crear el lote manual.";
                return RedirectToAction(nameof(Index));
            }

            var accountId = _currentUser.AccountId > 0 ? _currentUser.AccountId : 0;
            var resolvedDate = (batchDate.HasValue && batchDate.Value != default)
                ? DateTime.SpecifyKind(batchDate.Value.Date, DateTimeKind.Utc)
                : DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);

            var resolvedFolder = string.IsNullOrWhiteSpace(folderName)
                ? $"Manual_{resolvedDate:yyyyMMdd}"
                : folderName.Trim();

            var batch = new InvoiceBatch
            {
                AccountId = accountId > 0 ? accountId : null,
                UserId = userId > 0 ? userId : 1,
                ClientId = selectedClient?.Id,
                ClientName = resolvedClientName,
                FolderName = resolvedFolder,
                BatchDate = resolvedDate,
                CreatedAt = DateTime.UtcNow,
                TotalFiles = 0,
                SuccessCount = 0,
                FailedCount = 0
            };

            _context.InvoiceBatches.Add(batch);
            await _context.SaveChangesAsync();

            TempData["SuccessMessage"] = $"Lote manual #{batch.Id} creado para {resolvedClientName}. Ya puedes agregar facturas físicas.";
            return RedirectToAction(nameof(Details), new { id = batch.Id });
        }

        [HttpGet]
        public async Task<IActionResult> SearchInvoices(
    string? q = null,
    int? clientId = null,
    int? year = null,
    int? month = null)
        {
            var term = q?.Trim() ?? string.Empty;
            var clients = await _context.Clients
                .AsNoTracking()
                .OrderByDescending(c => c.IsActive)
                .ThenBy(c => c.Name)
                .ToListAsync();

            var results = new List<InvoiceSearchResultDto>();

            if (!string.IsNullOrWhiteSpace(term) || (clientId.HasValue && clientId.Value > 0))
            {
                var query = _context.Invoices
                    .AsNoTracking()
                    .Include(i => i.Batch!)
                        .ThenInclude(b => b.Client!)
                    .AsQueryable();

                if (!string.IsNullOrWhiteSpace(term))
                {
                    var lower = term.ToLower();
                    query = query.Where(i =>
                        (i.InvoiceNumber != null && i.InvoiceNumber.ToLower().Contains(lower)) ||
                        (i.SupplierName != null && i.SupplierName.ToLower().Contains(lower)) ||
                        (i.SupplierTaxId != null && i.SupplierTaxId.ToLower().Contains(lower)));
                }

                if (clientId.HasValue && clientId.Value > 0)
                {
                    query = query.Where(i =>
                        i.Batch != null &&
                        (i.Batch.ClientId == clientId.Value ||
                         (i.Batch.Client != null && i.Batch.Client.Id == clientId.Value)));
                }

                if (year.HasValue && year.Value >= 2020)
                {
                    query = query.Where(i => i.IssueDate.Year == year.Value);
                }

                if (month.HasValue && month.Value >= 1 && month.Value <= 12)
                {
                    query = query.Where(i => i.IssueDate.Month == month.Value);
                }

                results = await query
                    .OrderByDescending(i => i.IssueDate)
                    .ThenByDescending(i => i.Id)
                    .Take(100)
                    .Select(i => new InvoiceSearchResultDto
                    {
                        InvoiceId = i.Id,
                        BatchId = i.BatchId,
                        BatchFolderName = i.Batch != null ? i.Batch.FolderName : string.Empty,
                        BatchDate = i.Batch != null ? i.Batch.BatchDate : i.IssueDate,
                        ClientName = i.Batch != null
                            ? (i.Batch.Client != null ? i.Batch.Client.Name : i.Batch.ClientName)
                            : string.Empty,
                        OriginalFileName = i.OriginalFileName ?? string.Empty,
                        SupplierName = i.SupplierName ?? string.Empty,
                        SupplierTaxId = i.SupplierTaxId ?? string.Empty,
                        InvoiceNumber = i.InvoiceNumber ?? string.Empty,
                        IssueDate = i.IssueDate,
                        Subtotal = i.Subtotal,
                        TaxAmount = i.TaxAmount,
                        TotalAmount = i.TotalAmount,
                        Currency = string.IsNullOrWhiteSpace(i.Currency) ? "USD" : i.Currency
                    })
                    .ToListAsync();
            }

            ViewBag.Clients = clients;
            ViewBag.SearchTerm = term;
            ViewBag.SelectedClientId = clientId;
            ViewBag.SelectedYear = year;
            ViewBag.SelectedMonth = month;

            return View(results);
        }

        private async Task EnrichMissingTaxIdsFromHistoryAsync(int accountId, int batchId)
        {
            if (accountId <= 0 || batchId <= 0)
                return;

            var batchInvoicesMissingTaxId = await _context.Invoices
                .Where(i => i.BatchId == batchId &&
                            (i.SupplierTaxId == null || i.SupplierTaxId == "") &&
                            i.SupplierName != null && i.SupplierName != "")
                .ToListAsync();

            if (batchInvoicesMissingTaxId.Count == 0)
                return;

            var knownSuppliers = await _context.Invoices
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(i => i.AccountId == accountId &&
                            i.SupplierTaxId != null && i.SupplierTaxId != "" &&
                            i.SupplierName != null && i.SupplierName != "")
                .OrderByDescending(i => i.Id)
                .Select(i => new { i.SupplierName, i.SupplierTaxId })
                .Take(500)
                .ToListAsync();

            if (knownSuppliers.Count == 0)
                return;

            var taxIdBySupplier = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in knownSuppliers)
            {
                var key = item.SupplierName.Trim();
                if (!taxIdBySupplier.ContainsKey(key))
                {
                    taxIdBySupplier[key] = item.SupplierTaxId!.Trim();
                }
            }

            var changed = false;
            foreach (var inv in batchInvoicesMissingTaxId)
            {
                var key = inv.SupplierName.Trim();
                if (taxIdBySupplier.TryGetValue(key, out var knownTaxId))
                {
                    inv.SupplierTaxId = knownTaxId;
                    changed = true;
                }
            }

            if (changed)
            {
                await _context.SaveChangesAsync();
            }
        }

        private static string ResolveContentType(string fileName, string? providedContentType)
        {
            if (!string.IsNullOrWhiteSpace(providedContentType))
                return providedContentType;

            return Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".pdf" => "application/pdf",
                ".png" => "image/png",
                ".webp" => "image/webp",
                _ => "image/jpeg"
            };
        }

        private static DateTime ParseIssueDateUtc(string? rawDate)
        {
            if (!string.IsNullOrWhiteSpace(rawDate) &&
                DateTime.TryParseExact(
                    rawDate.Trim(),
                    new[] { "yyyy-MM-dd", "dd/MM/yyyy", "dd-MM-yyyy", "MM/dd/yyyy" },
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var parsed))
            {
                return DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
            }

            return DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);
        }

        private async Task<bool> IsCurrentUserSuperAdminAsync()
        {
            if (!_currentUser.IsAuthenticated)
                return false;

            var user = await _context.Users
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == _currentUser.UserId);

            var email = user?.Email?.Trim();
            if (string.IsNullOrWhiteSpace(email))
                return false;

            var normalizedEmail = email.ToLowerInvariant();

            return await _context.SuperAdmins
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(sa =>
                    sa.IsActive &&
                    sa.Email != null &&
                    sa.Email.ToLower() == normalizedEmail);
        }
    }
}