namespace InvoiceExtractor.Core.Entities
{
    public class InvoiceBatchException
    {
        public int Id { get; set; }
        public int BatchId { get; set; }
        public InvoiceBatch? Batch { get; set; }

        public string FileName { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}