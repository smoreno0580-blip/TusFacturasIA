namespace InvoiceExtractor.Core.Entities
{
    public class Invoice
    {
        public int Id { get; set; }
        public int? AccountId { get; set; }
        public Account? Account { get; set; }

        public int? BatchId { get; set; }
        public InvoiceBatch? Batch { get; set; }

        public int UserId { get; set; }
        public User User { get; set; } = null!;

        public string SupplierName { get; set; } = string.Empty;
        public string SupplierTaxId { get; set; } = string.Empty;
        public string InvoiceNumber { get; set; } = string.Empty;
        public DateTime IssueDate { get; set; }

        public decimal Subtotal { get; set; }
        public decimal TaxAmount { get; set; }
        public decimal TotalAmount { get; set; }
        public string Currency { get; set; } = "USD";

        public string OriginalFileName { get; set; } = string.Empty;
        public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;

        public ICollection<InvoiceItem> LineItems { get; set; } = new List<InvoiceItem>();
    }
}