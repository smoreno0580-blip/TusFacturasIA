using System.Text.Json;
using InvoiceExtractor.Core.DTOs;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace InvoiceExtractor.Infrastructure.Services
{
    public class BatchObservationService
    {
        private static readonly HashSet<string> PlaceholderSuppliers = new(StringComparer.OrdinalIgnoreCase)
        {
            "", "N/A", "NA", "S/N", "SIN NOMBRE", "PROVEEDOR NO IDENTIFICADO", "DESCONOCIDO", "UNKNOWN"
        };

        private readonly AppDbContext _context;

        public BatchObservationService(AppDbContext context)
        {
            _context = context;
        }

        public async Task<List<BatchObservationDto>> EvaluateBatchAsync(
            int accountId,
            int batchId,
            List<Invoice> batchInvoices,
            DateTime? batchDate = null,
            CancellationToken cancellationToken = default)
        {
            var observations = new List<BatchObservationDto>();
            var todayUtc = DateTime.UtcNow.Date;
            var oldDateThreshold = todayUtc.AddYears(-1);

            // 0. Monedas mezcladas dentro del lote
            var distinctCurrencies = batchInvoices
                .Select(i => i.Currency?.Trim().ToUpperInvariant())
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct()
                .ToList();

            if (distinctCurrencies.Count > 1)
            {
                observations.Add(new BatchObservationDto
                {
                    Severity = "INFO",
                    Code = "MIXED_CURRENCIES_IN_BATCH",
                    Message = $"Se detectaron múltiples monedas en el lote ({string.Join(", ", distinctCurrencies)}). Revisa los totales antes de consolidar."
                });
            }

            // 1. Duplicados dentro del mismo lote por Proveedor + N° Factura
            var groupsInBatch = batchInvoices
                .Where(i => !string.IsNullOrWhiteSpace(i.InvoiceNumber))
                .GroupBy(i => new
                {
                    Supplier = NormalizeKey(i.SupplierName),
                    InvoiceNo = NormalizeKey(i.InvoiceNumber)
                })
                .Where(g => g.Count() > 1);

            foreach (var grp in groupsInBatch)
            {
                var files = string.Join(", ", grp.Select(x => x.OriginalFileName ?? $"Factura #{x.Id}").Distinct());
                observations.Add(new BatchObservationDto
                {
                    Severity = "WARNING",
                    Code = "DUPLICATE_INVOICE_NUMBER",
                    InvoiceNumber = grp.First().InvoiceNumber,
                    SupplierName = grp.First().SupplierName,
                    Message = $"Número de factura '{grp.First().InvoiceNumber}' repetido {grp.Count()} veces en el lote ({files})."
                });
            }

            // 1b. Posible duplicado en el mismo lote por mismo Proveedor + mismo Monto + misma Fecha
            var amountGroupsInBatch = batchInvoices
                .Where(i => i.TotalAmount > 0 && !string.IsNullOrWhiteSpace(i.SupplierName))
                .GroupBy(i => new
                {
                    Supplier = NormalizeKey(i.SupplierName),
                    Amount = Math.Round(i.TotalAmount, 2),
                    IssueDay = i.IssueDate.Date
                })
                .Where(g => g.Count() > 1);

            foreach (var grp in amountGroupsInBatch)
            {
                var distinctInvoiceNumbers = grp
                    .Select(x => NormalizeKey(x.InvoiceNumber))
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Distinct()
                    .ToList();

                if (distinctInvoiceNumbers.Count <= 1)
                    continue;

                var files = string.Join(", ", grp.Select(x => x.OriginalFileName ?? $"Factura #{x.Id}").Distinct());
                observations.Add(new BatchObservationDto
                {
                    Severity = "WARNING",
                    Code = "POSSIBLE_DUPLICATE_AMOUNT_DATE",
                    SupplierName = grp.First().SupplierName,
                    Message = $"Posible duplicado en el lote para '{grp.First().SupplierName}': mismo monto ({grp.First().TotalAmount:N2}) y fecha ({grp.First().IssueDate:yyyy-MM-dd}) en {grp.Count()} archivos ({files})."
                });
            }

            // 2. Duplicados frente a facturas ya registradas en la misma cuenta
            var invoiceNumbersToCheck = batchInvoices
                .Where(i => !string.IsNullOrWhiteSpace(i.InvoiceNumber))
                .Select(i => i.InvoiceNumber!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (invoiceNumbersToCheck.Count > 0)
            {
                var existingInvoices = await _context.Invoices
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(i => i.AccountId == accountId &&
                                i.BatchId != batchId &&
                                i.InvoiceNumber != null &&
                                invoiceNumbersToCheck.Contains(i.InvoiceNumber))
                    .Select(i => new { i.Id, i.InvoiceNumber, i.SupplierName, i.BatchId, i.IssueDate })
                    .ToListAsync(cancellationToken);

                foreach (var inv in batchInvoices.Where(i => !string.IsNullOrWhiteSpace(i.InvoiceNumber)))
                {
                    var normNo = NormalizeKey(inv.InvoiceNumber);
                    var normSup = NormalizeKey(inv.SupplierName);

                    var match = existingInvoices.FirstOrDefault(ex =>
                        NormalizeKey(ex.InvoiceNumber) == normNo &&
                        (string.IsNullOrEmpty(normSup) || NormalizeKey(ex.SupplierName) == normSup));

                    if (match != null)
                    {
                        observations.Add(new BatchObservationDto
                        {
                            Severity = "WARNING",
                            Code = "DUPLICATE_INVOICE_HISTORICAL",
                            InvoiceId = inv.Id,
                            FileName = inv.OriginalFileName,
                            InvoiceNumber = inv.InvoiceNumber,
                            SupplierName = inv.SupplierName,
                            Message = $"La factura '{inv.InvoiceNumber}' ya existe registrada (ID #{match.Id}, Lote #{match.BatchId?.ToString() ?? "N/A"}, Fecha {match.IssueDate:yyyy-MM-dd})."
                        });
                    }
                }
            }

            // 3. Validaciones fiscales, de cálculo y período por factura
            foreach (var inv in batchInvoices)
            {
                if (string.IsNullOrWhiteSpace(inv.InvoiceNumber))
                {
                    observations.Add(new BatchObservationDto
                    {
                        Severity = "WARNING",
                        Code = "MISSING_INVOICE_NUMBER",
                        InvoiceId = inv.Id,
                        FileName = inv.OriginalFileName,
                        SupplierName = inv.SupplierName,
                        Message = "No se detectó número de factura en el documento."
                    });
                }

                var trimmedSupplier = inv.SupplierName?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(trimmedSupplier) || PlaceholderSuppliers.Contains(trimmedSupplier))
                {
                    observations.Add(new BatchObservationDto
                    {
                        Severity = "WARNING",
                        Code = "MISSING_SUPPLIER_NAME",
                        InvoiceId = inv.Id,
                        FileName = inv.OriginalFileName,
                        InvoiceNumber = inv.InvoiceNumber,
                        SupplierName = inv.SupplierName,
                        Message = "No se detectó el nombre del proveedor en el documento o aparece como genérico."
                    });
                }

                if (string.IsNullOrWhiteSpace(inv.SupplierTaxId))
                {
                    observations.Add(new BatchObservationDto
                    {
                        Severity = "WARNING",
                        Code = "MISSING_SUPPLIER_TAX_ID",
                        InvoiceId = inv.Id,
                        FileName = inv.OriginalFileName,
                        InvoiceNumber = inv.InvoiceNumber,
                        SupplierName = inv.SupplierName,
                        Message = "Falta RUC / NIT / identificación fiscal del proveedor. Verifica antes de aplicar crédito fiscal."
                    });
                }

                if (IsLikelyCreditNote(inv))
                {
                    observations.Add(new BatchObservationDto
                    {
                        Severity = "WARNING",
                        Code = "POSSIBLE_CREDIT_NOTE",
                        InvoiceId = inv.Id,
                        FileName = inv.OriginalFileName,
                        InvoiceNumber = inv.InvoiceNumber,
                        SupplierName = inv.SupplierName,
                        Message = $"Posible Nota de Crédito o devolución detectada ({inv.TotalAmount:N2}). Confirma el signo contable antes de consolidar."
                    });
                }

                if (inv.TotalAmount > 0 && (inv.Subtotal > 0 || inv.TaxAmount > 0))
                {
                    var expectedTotal = inv.Subtotal + inv.TaxAmount;
                    var diff = Math.Abs(expectedTotal - inv.TotalAmount);
                    if (diff > 0.02m)
                    {
                        observations.Add(new BatchObservationDto
                        {
                            Severity = "ERROR",
                            Code = "TOTAL_MISMATCH",
                            InvoiceId = inv.Id,
                            FileName = inv.OriginalFileName,
                            InvoiceNumber = inv.InvoiceNumber,
                            SupplierName = inv.SupplierName,
                            Message = $"Subtotal ({inv.Subtotal:N2}) + Impuesto ({inv.TaxAmount:N2}) = {expectedTotal:N2}, pero el Total extraído es {inv.TotalAmount:N2} (diferencia {diff:N2})."
                        });
                    }
                    else if (inv.Subtotal > 0 && inv.TaxAmount == 0)
                    {
                        observations.Add(new BatchObservationDto
                        {
                            Severity = "INFO",
                            Code = "TAX_EXEMPT_OR_ZERO_TAX",
                            InvoiceId = inv.Id,
                            FileName = inv.OriginalFileName,
                            InvoiceNumber = inv.InvoiceNumber,
                            SupplierName = inv.SupplierName,
                            Message = $"Factura sin impuesto (0.00) sobre subtotal de {inv.Subtotal:N2}. Confirma si es compra exenta o si falta extraer el impuesto."
                        });
                    }
                }
                else if (inv.TotalAmount > 0 && inv.Subtotal == 0 && inv.TaxAmount == 0)
                {
                    observations.Add(new BatchObservationDto
                    {
                        Severity = "INFO",
                        Code = "SUBTOTAL_TAX_NOT_EXTRACTED",
                        InvoiceId = inv.Id,
                        FileName = inv.OriginalFileName,
                        InvoiceNumber = inv.InvoiceNumber,
                        SupplierName = inv.SupplierName,
                        Message = $"Solo se extrajo el Total ({inv.TotalAmount:N2}) sin desglose de Subtotal e Impuesto."
                    });
                }

                if (inv.TotalAmount <= 0)
                {
                    observations.Add(new BatchObservationDto
                    {
                        Severity = inv.TotalAmount < 0 ? "WARNING" : "ERROR",
                        Code = "ZERO_OR_NEGATIVE_TOTAL",
                        InvoiceId = inv.Id,
                        FileName = inv.OriginalFileName,
                        InvoiceNumber = inv.InvoiceNumber,
                        SupplierName = inv.SupplierName,
                        Message = inv.TotalAmount < 0
                            ? $"El total extraído es negativo ({inv.TotalAmount:N2}). Verifica si corresponde a nota de crédito o error de lectura."
                            : "El monto total extraído es 0.00. Verifica si el documento se leyó correctamente."
                    });
                }

                if (inv.Subtotal < 0 || inv.TaxAmount < 0)
                {
                    observations.Add(new BatchObservationDto
                    {
                        Severity = "WARNING",
                        Code = "NEGATIVE_SUBTOTAL_OR_TAX",
                        InvoiceId = inv.Id,
                        FileName = inv.OriginalFileName,
                        InvoiceNumber = inv.InvoiceNumber,
                        SupplierName = inv.SupplierName,
                        Message = $"Se detectaron montos negativos en Subtotal ({inv.Subtotal:N2}) o Impuesto ({inv.TaxAmount:N2})."
                    });
                }

                if (inv.IssueDate != default)
                {
                    var issueDate = inv.IssueDate.Date;

                    if (batchDate.HasValue && batchDate.Value != default &&
                        (issueDate.Year != batchDate.Value.Year || issueDate.Month != batchDate.Value.Month))
                    {
                        observations.Add(new BatchObservationDto
                        {
                            Severity = "WARNING",
                            Code = "OUT_OF_BATCH_PERIOD",
                            InvoiceId = inv.Id,
                            FileName = inv.OriginalFileName,
                            InvoiceNumber = inv.InvoiceNumber,
                            SupplierName = inv.SupplierName,
                            Message = $"Fecha de emisión ({issueDate:yyyy-MM-dd}) pertenece a un período distinto al del lote ({batchDate.Value:MM/yyyy}). Verifica corte mensual."
                        });
                    }

                    if (issueDate > todayUtc.AddDays(1))
                    {
                        observations.Add(new BatchObservationDto
                        {
                            Severity = "WARNING",
                            Code = "FUTURE_ISSUE_DATE",
                            InvoiceId = inv.Id,
                            FileName = inv.OriginalFileName,
                            InvoiceNumber = inv.InvoiceNumber,
                            SupplierName = inv.SupplierName,
                            Message = $"La fecha de emisión ({issueDate:yyyy-MM-dd}) es posterior a la fecha actual."
                        });
                    }
                    else if (issueDate < oldDateThreshold)
                    {
                        observations.Add(new BatchObservationDto
                        {
                            Severity = "INFO",
                            Code = "OLD_ISSUE_DATE",
                            InvoiceId = inv.Id,
                            FileName = inv.OriginalFileName,
                            InvoiceNumber = inv.InvoiceNumber,
                            SupplierName = inv.SupplierName,
                            Message = $"La fecha de emisión ({issueDate:yyyy-MM-dd}) tiene más de 1 año de antigüedad."
                        });
                    }
                }
            }

            return observations;
        }

        private static bool IsLikelyCreditNote(Invoice inv)
        {
            if (inv.TotalAmount < 0 || inv.Subtotal < 0)
                return true;

            var combined = $"{inv.InvoiceNumber} {inv.OriginalFileName}".ToUpperInvariant();
            return combined.Contains("NOTA DE CREDITO")
                   || combined.Contains("NOTA CREDITO")
                   || combined.Contains("CREDIT NOTE")
                   || combined.StartsWith("NC-")
                   || combined.StartsWith("NC ")
                   || combined.Contains("_NC_")
                   || combined.Contains("-NC-");
        }

        public static string Serialize(List<BatchObservationDto> items) =>
            JsonSerializer.Serialize(items);

        public static List<BatchObservationDto> Deserialize(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new List<BatchObservationDto>();

            try
            {
                return JsonSerializer.Deserialize<List<BatchObservationDto>>(json) ?? new List<BatchObservationDto>();
            }
            catch
            {
                return new List<BatchObservationDto>();
            }
        }

        private static string NormalizeKey(string? value) =>
            string.IsNullOrWhiteSpace(value)
                ? string.Empty
                : new string(value.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
    }
}