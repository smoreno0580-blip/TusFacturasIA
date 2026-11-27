namespace InvoiceExtractor.Core.DTOs
{
    public class InvoiceSearchResultDto
    {
        public int InvoiceId { get; set; }
        public int? BatchId { get; set; }
        public string BatchFolderName { get; set; } = string.Empty;
        public DateTime BatchDate { get; set; }
        public string ClientName { get; set; } = string.Empty;
        public string OriginalFileName { get; set; } = string.Empty;
        public string SupplierName { get; set; } = string.Empty;
        public string SupplierTaxId { get; set; } = string.Empty;
        public string InvoiceNumber { get; set; } = string.Empty;
        public DateTime IssueDate { get; set; }
        public decimal Subtotal { get; set; }
        public decimal TaxAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public string Currency { get; set; } = "USD";
    }
}