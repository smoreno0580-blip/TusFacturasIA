using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using InvoiceExtractor.Core.DTOs;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace InvoiceExtractor.Infrastructure.Services
{
    public class BatchInvoiceService
    {
        public const int MaxFilesPerBatch = 100;

        // Tarifas de referencia en USD por documento para calibrar costos operativos
        private const decimal EstimatedTextDocCostUsd = 0.0004m;
        private const decimal EstimatedVisionDocCostUsd = 0.0012m;

        private readonly AppDbContext _context;
        private readonly IOpenAiService _extractorService;
        private readonly AiModelConfigService _aiModelConfigService;
        private readonly SubscriptionQuotaService _quotaService;
        private readonly ICurrentUserService _currentUser;
        private readonly ILogger<BatchInvoiceService> _logger;

        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".png", ".jpg", ".jpeg", ".webp"
        };

        public BatchInvoiceService(
            AppDbContext context,
            IOpenAiService extractorService,
            AiModelConfigService aiModelConfigService,
            SubscriptionQuotaService quotaService,
            ICurrentUserService currentUser,
            ILogger<BatchInvoiceService> logger)
        {
            _context = context;
            _extractorService = extractorService;
            _aiModelConfigService = aiModelConfigService;
            _quotaService = quotaService;
            _currentUser = currentUser;
            _logger = logger;
        }

        public async Task<BatchProcessResultDto> ProcessFolderBatchAsync(
            string clientName,
            DateTime batchDate,
            IEnumerable<IFormFile> files)
        {
            var accountId = _currentUser.AccountId;
            var userId = _currentUser.UserId;

            var validFiles = (files ?? Enumerable.Empty<IFormFile>())
                .Where(f => f.Length > 0 && AllowedExtensions.Contains(Path.GetExtension(f.FileName)))
                .ToList();

            if (validFiles.Count > MaxFilesPerBatch)
            {
                throw new InvalidOperationException(
                    $"El lote excede el máximo permitido de {MaxFilesPerBatch} documentos por carga ({validFiles.Count} recibidos). Divide la carpeta en lotes de hasta {MaxFilesPerBatch} archivos.");
            }

            var quotaBefore = await _quotaService.GetCurrentAccountQuotaAsync();
            int monthlyLimitBefore = quotaBefore?.MonthlyLimit ?? 0;
            int usedThisMonthBefore = quotaBefore?.UsedThisMonth ?? 0;
            int remainingMonthlyBefore = monthlyLimitBefore - usedThisMonthBefore;
            if (remainingMonthlyBefore < 0) remainingMonthlyBefore = 0;

            var activeModel = await _aiModelConfigService.GetDefaultOrFallbackAsync("INVOICE_EXTRACTION");
            var isFreeProvider = string.Equals(activeModel.Provider, AiModelConfigService.DefaultProvider, StringComparison.OrdinalIgnoreCase);

            var firstRelativePath = validFiles.FirstOrDefault()?.FileName ?? string.Empty;
            var folderName = ExtractFolderName(firstRelativePath);

            var batch = new InvoiceBatch
            {
                AccountId = accountId,
                UserId = userId,
                ClientName = string.IsNullOrWhiteSpace(clientName) ? "Cliente General" : clientName.Trim(),
                BatchDate = DateTime.SpecifyKind(batchDate.Date, DateTimeKind.Utc),
                FolderName = folderName,
                TotalFiles = validFiles.Count,
                EstimatedCostUsd = 0m,
                ActualCostUsd = 0m,
                CreatedAt = DateTime.UtcNow
            };

            _context.InvoiceBatches.Add(batch);
            await _context.SaveChangesAsync();

            // Control de duplicados dentro del lote y contra facturas ya registradas en la cuenta
            var seenFileHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seenInvoicesInBatch = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var existingInvoiceKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (accountId > 0)
            {
                var priorInvoices = await _context.Invoices
                    .AsNoTracking()
                    .Where(i => i.AccountId == accountId && !string.IsNullOrWhiteSpace(i.InvoiceNumber))
                    .Select(i => new { i.SupplierTaxId, i.SupplierName, i.InvoiceNumber, i.OriginalFileName })
                    .ToListAsync();

                foreach (var p in priorInvoices)
                {
                    var key = BuildInvoiceDuplicateKey(p.SupplierTaxId, p.SupplierName, p.InvoiceNumber);
                    if (!string.IsNullOrWhiteSpace(key))
                        existingInvoiceKeys.Add(key);
                }
            }

            int billableDocumentsCount = 0;

            foreach (var file in validFiles)
            {
                var cleanFileName = Path.GetFileName(file.FileName);
                var ext = Path.GetExtension(cleanFileName).ToLowerInvariant();
                var unitEstimatedCost = ext == ".pdf" ? EstimatedTextDocCostUsd : EstimatedVisionDocCostUsd;

                try
                {
                    byte[] fileBytes;
                    await using (var ms = new MemoryStream())
                    {
                        await file.CopyToAsync(ms);
                        fileBytes = ms.ToArray();
                    }

                    // 1. Verificar archivo idéntico dentro del mismo lote (SHA-256)
                    var fileHash = ComputeSha256Hex(fileBytes);
                    if (seenFileHashes.TryGetValue(fileHash, out var firstDuplicateFile))
                    {
                        batch.FailedCount++;
                        batch.Exceptions.Add(new InvoiceBatchException
                        {
                            BatchId = batch.Id,
                            FileName = cleanFileName,
                            Reason = $"Archivo duplicado en el lote (idéntico a '{firstDuplicateFile}'). Se cargó solo una vez.",
                            CreatedAt = DateTime.UtcNow
                        });
                        continue;
                    }
                    seenFileHashes[fileHash] = cleanFileName;

                    await using var stream = new MemoryStream(fileBytes);
                    var contentType = ResolveContentType(cleanFileName, file.ContentType);

                    var dto = await _extractorService.ExtractInvoiceDataAsync(stream, contentType);

                    batch.EstimatedCostUsd += unitEstimatedCost;
                    if (!isFreeProvider)
                    {
                        batch.ActualCostUsd += unitEstimatedCost;
                    }

                    if (dto is null || (string.IsNullOrWhiteSpace(dto.InvoiceNumber) && dto.TotalAmount <= 0))
                    {
                        batch.FailedCount++;
                        batch.Exceptions.Add(new InvoiceBatchException
                        {
                            BatchId = batch.Id,
                            FileName = cleanFileName,
                            Reason = "No se pudo extraer información válida de la factura o el archivo resultó ilegible.",
                            CreatedAt = DateTime.UtcNow
                        });
                        continue;
                    }

                    var supplierName = string.IsNullOrWhiteSpace(dto.SupplierName)
                        ? "Proveedor no identificado"
                        : dto.SupplierName.Trim();
                    var supplierTaxId = dto.SupplierTaxId?.Trim() ?? string.Empty;
                    var invoiceNumber = dto.InvoiceNumber?.Trim() ?? string.Empty;

                    // 2. Verificar misma factura en otro archivo del lote o ya cargada previamente en la cuenta
                    var invoiceKey = BuildInvoiceDuplicateKey(supplierTaxId, supplierName, invoiceNumber);
                    if (!string.IsNullOrWhiteSpace(invoiceKey))
                    {
                        if (seenInvoicesInBatch.TryGetValue(invoiceKey, out var originalBatchFile))
                        {
                            batch.FailedCount++;
                            batch.Exceptions.Add(new InvoiceBatchException
                            {
                                BatchId = batch.Id,
                                FileName = cleanFileName,
                                Reason = $"Factura duplicada en el lote (N° '{invoiceNumber}' de '{supplierName}', ya registrada desde '{originalBatchFile}'). Se cargó solo una vez.",
                                CreatedAt = DateTime.UtcNow
                            });
                            continue;
                        }

                        if (existingInvoiceKeys.Contains(invoiceKey))
                        {
                            batch.FailedCount++;
                            batch.Exceptions.Add(new InvoiceBatchException
                            {
                                BatchId = batch.Id,
                                FileName = cleanFileName,
                                Reason = $"Factura duplicada detectada (N° '{invoiceNumber}' de '{supplierName}' ya existe registrada anteriormente). Se omitió para evitar duplicación.",
                                CreatedAt = DateTime.UtcNow
                            });
                            continue;
                        }
                    }

                    var invoice = new Invoice
                    {
                        AccountId = accountId,
                        BatchId = batch.Id,
                        UserId = userId,
                        OriginalFileName = cleanFileName,
                        SupplierName = supplierName,
                        SupplierTaxId = supplierTaxId,
                        InvoiceNumber = invoiceNumber,
                        IssueDate = ParseIssueDateUtc(dto.IssueDate),
                        Subtotal = dto.Subtotal,
                        TaxAmount = dto.TaxAmount,
                        TotalAmount = dto.TotalAmount,
                        Currency = string.IsNullOrWhiteSpace(dto.Currency) ? "USD" : dto.Currency.Trim(),
                        ProcessedAt = DateTime.UtcNow,
                        LineItems = dto.LineItems?.Select(item => new InvoiceItem
                        {
                            Description = string.IsNullOrWhiteSpace(item.Description) ? "Ítem" : item.Description.Trim(),
                            Quantity = item.Quantity,
                            UnitPrice = item.UnitPrice,
                            Total = item.Total
                        }).ToList() ?? new List<InvoiceItem>()
                    };

                    _context.Invoices.Add(invoice);
                    batch.SuccessCount++;
                    billableDocumentsCount++;

                    if (!string.IsNullOrWhiteSpace(invoiceKey))
                    {
                        seenInvoicesInBatch[invoiceKey] = cleanFileName;
                        existingInvoiceKeys.Add(invoiceKey);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error al procesar {FileName} en el lote {BatchId}", cleanFileName, batch.Id);
                    batch.FailedCount++;

                    var shortReason = ex.Message.Length > 450 ? ex.Message[..450] : ex.Message;
                    batch.Exceptions.Add(new InvoiceBatchException
                    {
                        BatchId = batch.Id,
                        FileName = cleanFileName,
                        Reason = $"Error de procesamiento: {shortReason}",
                        CreatedAt = DateTime.UtcNow
                    });
                }
            }

            batch.EstimatedCostUsd = Math.Round(batch.EstimatedCostUsd, 6, MidpointRounding.AwayFromZero);
            batch.ActualCostUsd = Math.Round(batch.ActualCostUsd, 6, MidpointRounding.AwayFromZero);

            // Descontar créditos extra solo sobre los documentos efectivamente cargados que superen el cupo mensual
            int extraNeededForBatch = billableDocumentsCount - remainingMonthlyBefore;
            if (extraNeededForBatch < 0) extraNeededForBatch = 0;

            if (extraNeededForBatch > 0 && accountId > 0)
            {
                var creditRecord = await _context.AccountDocumentCredits
                    .IgnoreQueryFilters()
                    .FirstOrDefaultAsync(c => c.AccountId == accountId);

                if (creditRecord is not null && creditRecord.Balance > 0)
                {
                    int newBalance = creditRecord.Balance - extraNeededForBatch;
                    creditRecord.Balance = newBalance > 0 ? newBalance : 0;
                    creditRecord.UpdatedAt = DateTime.UtcNow;
                }
            }

            await _context.SaveChangesAsync();

            return new BatchProcessResultDto
            {
                BatchId = batch.Id,
                ClientName = batch.ClientName,
                BatchDate = batch.BatchDate,
                FolderName = batch.FolderName,
                TotalFiles = batch.TotalFiles,
                SuccessCount = batch.SuccessCount,
                FailedCount = batch.FailedCount,
                EstimatedCostUsd = batch.EstimatedCostUsd,
                ActualCostUsd = batch.ActualCostUsd,
                Exceptions = batch.Exceptions.Select(e => new BatchExceptionDto
                {
                    FileName = e.FileName,
                    Reason = e.Reason
                }).ToList()
            };
        }

        private static string ComputeSha256Hex(byte[] bytes)
        {
            var hash = SHA256.HashData(bytes);
            return Convert.ToHexString(hash);
        }

        private static string BuildInvoiceDuplicateKey(string? supplierTaxId, string? supplierName, string? invoiceNumber)
        {
            var normNumber = NormalizeToken(invoiceNumber);
            if (string.IsNullOrWhiteSpace(normNumber))
                return string.Empty;

            var normSupplier = !string.IsNullOrWhiteSpace(supplierTaxId)
                ? NormalizeToken(supplierTaxId)
                : NormalizeToken(supplierName);

            if (string.IsNullOrWhiteSpace(normSupplier))
                return $"DOC:{normNumber}";

            return $"{normSupplier}|{normNumber}";
        }

        private static string NormalizeToken(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var sb = new StringBuilder(value.Length);
            foreach (var ch in value.Trim().ToUpperInvariant())
            {
                if (char.IsLetterOrDigit(ch))
                    sb.Append(ch);
            }
            return sb.ToString();
        }

        private static string ExtractFolderName(string relativeOrFileName)
        {
            if (string.IsNullOrWhiteSpace(relativeOrFileName))
                return "Carpeta sin nombre";

            if (relativeOrFileName.Contains('/'))
                return relativeOrFileName.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Carpeta";

            if (relativeOrFileName.Contains('\\'))
                return relativeOrFileName.Split('\\', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Carpeta";

            return "Archivos seleccionados";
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
    }
}