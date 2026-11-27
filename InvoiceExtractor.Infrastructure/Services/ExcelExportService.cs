using ClosedXML.Excel;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;

namespace InvoiceExtractor.Infrastructure.Services
{
    public class ExcelExportService : IExcelExportService
    {
        public byte[] ExportInvoicesToExcel(IEnumerable<Invoice> invoices)
        {
            using var workbook = new XLWorkbook();
            PopulateInvoicesWorksheet(workbook.Worksheets.Add("Facturas Procesadas"), invoices ?? Enumerable.Empty<Invoice>());

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            return stream.ToArray();
        }

        public byte[] ExportBatchReportToExcel(InvoiceBatch batch)
        {
            using var workbook = new XLWorkbook();

            var invoiceWs = workbook.Worksheets.Add("Facturas Procesadas");
            PopulateInvoicesWorksheet(invoiceWs, batch.Invoices ?? Enumerable.Empty<Invoice>());

            var exceptionsWs = workbook.Worksheets.Add("Excepciones");
            PopulateExceptionsWorksheet(
                exceptionsWs,
                (batch.Exceptions ?? Enumerable.Empty<InvoiceBatchException>())
                    .Select(ex => new ConsolidatedExceptionRow(
                        batch.Id,
                        batch.ClientName,
                        batch.BatchDate,
                        batch.FolderName,
                        ex)));

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            return stream.ToArray();
        }

        public byte[] ExportMonthlyClientConsolidatedToExcel(
            string clientName,
            int year,
            int month,
            IEnumerable<InvoiceBatch> batches)
        {
            var orderedBatches = (batches ?? Enumerable.Empty<InvoiceBatch>())
                .OrderBy(b => b.BatchDate)
                .ThenBy(b => b.Id)
                .ToList();

            var consolidatedInvoices = orderedBatches
                .SelectMany(b => (b.Invoices ?? Enumerable.Empty<Invoice>())
                    .Select(inv => new ConsolidatedInvoiceRow(b, inv)))
                .OrderBy(x => x.Invoice.IssueDate)
                .ThenBy(x => x.Batch.Id)
                .ThenBy(x => x.Invoice.Id)
                .ToList();

            var consolidatedExceptions = orderedBatches
                .SelectMany(b => (b.Exceptions ?? Enumerable.Empty<InvoiceBatchException>())
                    .Select(ex => new ConsolidatedExceptionRow(
                        b.Id,
                        string.IsNullOrWhiteSpace(b.ClientName) ? clientName : b.ClientName,
                        b.BatchDate,
                        b.FolderName,
                        ex)))
                .OrderBy(x => x.BatchDate)
                .ThenBy(x => x.BatchId)
                .ThenBy(x => x.Exception.Id)
                .ToList();

            using var workbook = new XLWorkbook();

            var summaryWs = workbook.Worksheets.Add("Resumen Mensual");
            PopulateMonthlySummaryWorksheet(
                summaryWs,
                clientName,
                year,
                month,
                orderedBatches,
                consolidatedInvoices.Select(x => x.Invoice).ToList(),
                consolidatedExceptions.Count);

            var invoicesWs = workbook.Worksheets.Add("Facturas Consolidadas");
            PopulateConsolidatedInvoicesWorksheet(invoicesWs, consolidatedInvoices);

            var exceptionsWs = workbook.Worksheets.Add("Excepciones");
            PopulateExceptionsWorksheet(exceptionsWs, consolidatedExceptions);

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            return stream.ToArray();
        }

        private static void PopulateMonthlySummaryWorksheet(
            IXLWorksheet worksheet,
            string clientName,
            int year,
            int month,
            IReadOnlyCollection<InvoiceBatch> batches,
            IReadOnlyCollection<Invoice> invoices,
            int pendingExceptionsCount)
        {
            worksheet.Cell(1, 1).Value = "CONSOLIDADO MENSUAL POR CLIENTE";
            worksheet.Cell(1, 1).Style.Font.Bold = true;
            worksheet.Cell(1, 1).Style.Font.FontSize = 14;
            worksheet.Cell(1, 1).Style.Font.FontColor = XLColor.FromHtml("#065F46");

            worksheet.Cell(2, 1).Value = "Cliente:";
            worksheet.Cell(2, 1).Style.Font.Bold = true;
            worksheet.Cell(2, 2).Value = clientName;

            worksheet.Cell(3, 1).Value = "Período:";
            worksheet.Cell(3, 1).Style.Font.Bold = true;
            worksheet.Cell(3, 2).Value = $"{month:00}/{year}";

            worksheet.Cell(4, 1).Value = "Lotes Incluidos:";
            worksheet.Cell(4, 1).Style.Font.Bold = true;
            worksheet.Cell(4, 2).Value = batches.Count;

            worksheet.Cell(5, 1).Value = "Facturas Procesadas:";
            worksheet.Cell(5, 1).Style.Font.Bold = true;
            worksheet.Cell(5, 2).Value = invoices.Count;

            worksheet.Cell(6, 1).Value = "Excepciones en Lotes:";
            worksheet.Cell(6, 1).Style.Font.Bold = true;
            worksheet.Cell(6, 2).Value = pendingExceptionsCount;

            worksheet.Cell(8, 1).Value = "Subtotal Mes:";
            worksheet.Cell(8, 1).Style.Font.Bold = true;
            worksheet.Cell(8, 2).Value = invoices.Sum(i => i.Subtotal);
            worksheet.Cell(8, 2).Style.NumberFormat.Format = "$#,##0.00";

            worksheet.Cell(9, 1).Value = "Impuestos Mes:";
            worksheet.Cell(9, 1).Style.Font.Bold = true;
            worksheet.Cell(9, 2).Value = invoices.Sum(i => i.TaxAmount);
            worksheet.Cell(9, 2).Style.NumberFormat.Format = "$#,##0.00";

            worksheet.Cell(10, 1).Value = "Monto Total Mes:";
            worksheet.Cell(10, 1).Style.Font.Bold = true;
            worksheet.Cell(10, 2).Value = invoices.Sum(i => i.TotalAmount);
            worksheet.Cell(10, 2).Style.Font.Bold = true;
            worksheet.Cell(10, 2).Style.NumberFormat.Format = "$#,##0.00";

            const int batchHeaderRow = 13;
            var batchHeader = worksheet.Row(batchHeaderRow);
            batchHeader.Style.Font.Bold = true;
            batchHeader.Style.Fill.BackgroundColor = XLColor.FromHtml("#059669");
            batchHeader.Style.Font.FontColor = XLColor.White;

            worksheet.Cell(batchHeaderRow, 1).Value = "Lote";
            worksheet.Cell(batchHeaderRow, 2).Value = "Fecha Lote";
            worksheet.Cell(batchHeaderRow, 3).Value = "Carpeta";
            worksheet.Cell(batchHeaderRow, 4).Value = "Total Docs";
            worksheet.Cell(batchHeaderRow, 5).Value = "Exitosas";
            worksheet.Cell(batchHeaderRow, 6).Value = "Excepciones";
            worksheet.Cell(batchHeaderRow, 7).Value = "Subtotal Lote";
            worksheet.Cell(batchHeaderRow, 8).Value = "Impuesto Lote";
            worksheet.Cell(batchHeaderRow, 9).Value = "Total Lote";

            int row = batchHeaderRow + 1;
            int dataStartRow = row;
            foreach (var b in batches)
            {
                var bInvoices = b.Invoices ?? Enumerable.Empty<Invoice>();
                worksheet.Cell(row, 1).Value = $"#{b.Id}";
                worksheet.Cell(row, 2).Value = b.BatchDate.ToString("yyyy-MM-dd");
                worksheet.Cell(row, 3).Value = b.FolderName;
                worksheet.Cell(row, 4).Value = b.TotalFiles;
                worksheet.Cell(row, 5).Value = b.SuccessCount;
                worksheet.Cell(row, 6).Value = b.FailedCount;
                worksheet.Cell(row, 7).Value = bInvoices.Sum(i => i.Subtotal);
                worksheet.Cell(row, 8).Value = bInvoices.Sum(i => i.TaxAmount);
                worksheet.Cell(row, 9).Value = bInvoices.Sum(i => i.TotalAmount);

                for (int col = 7; col <= 9; col++)
                {
                    worksheet.Cell(row, col).Style.NumberFormat.Format = "$#,##0.00";
                }

                row++;
            }

            if (row > dataStartRow)
            {
                int lastDataRow = row - 1;
                worksheet.Cell(row, 6).Value = "TOTALES";
                worksheet.Cell(row, 6).Style.Font.Bold = true;

                worksheet.Cell(row, 7).FormulaA1 = $"SUM(G{dataStartRow}:G{lastDataRow})";
                worksheet.Cell(row, 8).FormulaA1 = $"SUM(H{dataStartRow}:H{lastDataRow})";
                worksheet.Cell(row, 9).FormulaA1 = $"SUM(I{dataStartRow}:I{lastDataRow})";

                for (int col = 7; col <= 9; col++)
                {
                    worksheet.Cell(row, col).Style.Font.Bold = true;
                    worksheet.Cell(row, col).Style.NumberFormat.Format = "$#,##0.00";
                }
            }

            worksheet.Columns().AdjustToContents();
        }

        private static void PopulateConsolidatedInvoicesWorksheet(
            IXLWorksheet worksheet,
            IReadOnlyCollection<ConsolidatedInvoiceRow> rows)
        {
            var headerRow = worksheet.Row(1);
            headerRow.Style.Font.Bold = true;
            headerRow.Style.Fill.BackgroundColor = XLColor.FromHtml("#059669");
            headerRow.Style.Font.FontColor = XLColor.White;

            worksheet.Cell(1, 1).Value = "Lote";
            worksheet.Cell(1, 2).Value = "Fecha Lote";
            worksheet.Cell(1, 3).Value = "Carpeta";
            worksheet.Cell(1, 4).Value = "Archivo";
            worksheet.Cell(1, 5).Value = "N° Factura";
            worksheet.Cell(1, 6).Value = "Proveedor";
            worksheet.Cell(1, 7).Value = "RUC / NIT";
            worksheet.Cell(1, 8).Value = "Fecha Emisión";
            worksheet.Cell(1, 9).Value = "Subtotal";
            worksheet.Cell(1, 10).Value = "Impuesto";
            worksheet.Cell(1, 11).Value = "Total";
            worksheet.Cell(1, 12).Value = "Moneda";

            int row = 2;
            foreach (var item in rows)
            {
                var inv = item.Invoice;
                worksheet.Cell(row, 1).Value = $"#{item.Batch.Id}";
                worksheet.Cell(row, 2).Value = item.Batch.BatchDate.ToString("yyyy-MM-dd");
                worksheet.Cell(row, 3).Value = item.Batch.FolderName;
                worksheet.Cell(row, 4).Value = inv.OriginalFileName;
                worksheet.Cell(row, 5).Value = inv.InvoiceNumber;
                worksheet.Cell(row, 6).Value = inv.SupplierName;
                worksheet.Cell(row, 7).Value = inv.SupplierTaxId;
                worksheet.Cell(row, 8).Value = inv.IssueDate.ToString("yyyy-MM-dd");
                worksheet.Cell(row, 9).Value = inv.Subtotal;
                worksheet.Cell(row, 10).Value = inv.TaxAmount;
                worksheet.Cell(row, 11).Value = inv.TotalAmount;
                worksheet.Cell(row, 12).Value = inv.Currency;

                for (int col = 9; col <= 11; col++)
                {
                    worksheet.Cell(row, col).Style.NumberFormat.Format = "$#,##0.00";
                }

                row++;
            }

            if (row > 2)
            {
                worksheet.Cell(row, 8).Value = "TOTALES";
                worksheet.Cell(row, 8).Style.Font.Bold = true;

                worksheet.Cell(row, 9).FormulaA1 = $"SUM(I2:I{row - 1})";
                worksheet.Cell(row, 10).FormulaA1 = $"SUM(J2:J{row - 1})";
                worksheet.Cell(row, 11).FormulaA1 = $"SUM(K2:K{row - 1})";

                for (int col = 9; col <= 11; col++)
                {
                    worksheet.Cell(row, col).Style.Font.Bold = true;
                    worksheet.Cell(row, col).Style.NumberFormat.Format = "$#,##0.00";
                }
            }

            worksheet.Columns().AdjustToContents();
        }

        private static void PopulateExceptionsWorksheet(
            IXLWorksheet worksheet,
            IEnumerable<ConsolidatedExceptionRow> exceptions)
        {
            worksheet.Cell(1, 1).Value = "Lote";
            worksheet.Cell(1, 2).Value = "Cliente";
            worksheet.Cell(1, 3).Value = "Fecha Lote";
            worksheet.Cell(1, 4).Value = "Carpeta";
            worksheet.Cell(1, 5).Value = "Archivo";
            worksheet.Cell(1, 6).Value = "Motivo de Excepción";
            worksheet.Cell(1, 7).Value = "Fecha Registro (UTC)";

            var exHeader = worksheet.Row(1);
            exHeader.Style.Font.Bold = true;
            exHeader.Style.Fill.BackgroundColor = XLColor.FromHtml("#059669");
            exHeader.Style.Font.FontColor = XLColor.White;

            int exRow = 2;
            foreach (var item in exceptions)
            {
                worksheet.Cell(exRow, 1).Value = $"#{item.BatchId}";
                worksheet.Cell(exRow, 2).Value = item.ClientName;
                worksheet.Cell(exRow, 3).Value = item.BatchDate.ToString("yyyy-MM-dd");
                worksheet.Cell(exRow, 4).Value = item.FolderName;
                worksheet.Cell(exRow, 5).Value = item.Exception.FileName;
                worksheet.Cell(exRow, 6).Value = item.Exception.Reason;
                worksheet.Cell(exRow, 7).Value = item.Exception.CreatedAt.ToString("yyyy-MM-dd HH:mm");
                exRow++;
            }

            worksheet.Columns().AdjustToContents();
        }

        private static void PopulateInvoicesWorksheet(IXLWorksheet worksheet, IEnumerable<Invoice> invoices)
        {
            // Estilos del Encabezado (Paleta Verde Esmeralda)
            var headerRow = worksheet.Row(1);
            headerRow.Style.Font.Bold = true;
            headerRow.Style.Fill.BackgroundColor = XLColor.FromHtml("#059669"); // Emerald 600
            headerRow.Style.Font.FontColor = XLColor.White;

            // Títulos de columnas
            worksheet.Cell(1, 1).Value = "ID";
            worksheet.Cell(1, 2).Value = "N° Factura";
            worksheet.Cell(1, 3).Value = "Proveedor";
            worksheet.Cell(1, 4).Value = "RUC / NIT";
            worksheet.Cell(1, 5).Value = "Fecha Emisión";
            worksheet.Cell(1, 6).Value = "Subtotal";
            worksheet.Cell(1, 7).Value = "Impuesto";
            worksheet.Cell(1, 8).Value = "Total";
            worksheet.Cell(1, 9).Value = "Moneda";
            worksheet.Cell(1, 10).Value = "Fecha Procesado";

            int row = 2;
            foreach (var inv in invoices)
            {
                worksheet.Cell(row, 1).Value = inv.Id;
                worksheet.Cell(row, 2).Value = inv.InvoiceNumber;
                worksheet.Cell(row, 3).Value = inv.SupplierName;
                worksheet.Cell(row, 4).Value = inv.SupplierTaxId;
                worksheet.Cell(row, 5).Value = inv.IssueDate.ToString("yyyy-MM-dd");
                worksheet.Cell(row, 6).Value = inv.Subtotal;
                worksheet.Cell(row, 7).Value = inv.TaxAmount;
                worksheet.Cell(row, 8).Value = inv.TotalAmount;
                worksheet.Cell(row, 9).Value = inv.Currency;
                worksheet.Cell(row, 10).Value = inv.ProcessedAt.ToString("yyyy-MM-dd HH:mm");

                // Formato numérico de moneda
                worksheet.Cell(row, 6).Style.NumberFormat.Format = "$#,##0.00";
                worksheet.Cell(row, 7).Style.NumberFormat.Format = "$#,##0.00";
                worksheet.Cell(row, 8).Style.NumberFormat.Format = "$#,##0.00";

                row++;
            }

            if (row > 2)
            {
                worksheet.Cell(row, 5).Value = "TOTALES";
                worksheet.Cell(row, 5).Style.Font.Bold = true;

                worksheet.Cell(row, 6).FormulaA1 = $"SUM(F2:F{row - 1})";
                worksheet.Cell(row, 7).FormulaA1 = $"SUM(G2:G{row - 1})";
                worksheet.Cell(row, 8).FormulaA1 = $"SUM(H2:H{row - 1})";

                for (int col = 6; col <= 8; col++)
                {
                    worksheet.Cell(row, col).Style.Font.Bold = true;
                    worksheet.Cell(row, col).Style.NumberFormat.Format = "$#,##0.00";
                }
            }

            worksheet.Columns().AdjustToContents();
        }

        private sealed record ConsolidatedInvoiceRow(InvoiceBatch Batch, Invoice Invoice);

        private sealed record ConsolidatedExceptionRow(
            int BatchId,
            string ClientName,
            DateTime BatchDate,
            string FolderName,
            InvoiceBatchException Exception);
    }
}