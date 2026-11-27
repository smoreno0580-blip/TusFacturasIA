using InvoiceExtractor.Core.Entities;

namespace InvoiceExtractor.Core.Interfaces
{
    public interface IExcelExportService
    {
        byte[] ExportInvoicesToExcel(IEnumerable<Invoice> invoices);

        byte[] ExportMonthlyClientConsolidatedToExcel(
            string clientName,
            int year,
            int month,
            IEnumerable<InvoiceBatch> batches);
    }
}