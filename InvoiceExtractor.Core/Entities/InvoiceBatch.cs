namespace InvoiceExtractor.Core.Entities
{
    public class InvoiceBatch
    {
        public int Id { get; set; }
        public int? AccountId { get; set; }
        public Account? Account { get; set; }

        public int? ClientId { get; set; }
        public Client? Client { get; set; }

        public string ClientName { get; set; } = string.Empty;
        public DateTime BatchDate { get; set; }
        public string FolderName { get; set; } = string.Empty;

        public int TotalFiles { get; set; }
        public int SuccessCount { get; set; }
        public int FailedCount { get; set; }

        public decimal EstimatedCostUsd { get; set; }
        public decimal ActualCostUsd { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public int UserId { get; set; }
        public User? User { get; set; }

        public ICollection<Invoice> Invoices { get; set; } = new List<Invoice>();
        public ICollection<InvoiceBatchException> Exceptions { get; set; } = new List<InvoiceBatchException>();
    }
}