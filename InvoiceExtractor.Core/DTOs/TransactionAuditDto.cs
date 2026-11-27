using InvoiceExtractor.Core.Entities;

namespace InvoiceExtractor.Core.DTOs
{
    public class TransactionAuditItemDto
    {
        public int Id { get; set; }
        public int AccountId { get; set; }
        public string AccountName { get; set; } = string.Empty;
        public string TransactionType { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public int DocumentDelta { get; set; }
        public decimal? AmountPaid { get; set; }
        public string? PaymentMethodName { get; set; }
        public string? PaymentReference { get; set; }
        public string? TargetPlanName { get; set; }
        public int? BatchId { get; set; }
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? ReviewedByEmail { get; set; }
        public DateTime? ReviewedAt { get; set; }
    }

    public class TransactionAuditReportDto
    {
        public int? SelectedAccountId { get; set; }
        public string? SelectedTransactionType { get; set; }
        public string? SelectedStatus { get; set; }
        public string? SearchTerm { get; set; }
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }

        public List<Account> Accounts { get; set; } = new();
        public List<TransactionAuditItemDto> Transactions { get; set; } = new();

        public int TotalCount => Transactions.Count;
        public decimal TotalAmountApproved => Transactions
            .Where(t => string.Equals(t.Status, "APPROVED", StringComparison.OrdinalIgnoreCase))
            .Sum(t => t.AmountPaid ?? 0m);
        public decimal TotalAmountPending => Transactions
            .Where(t => string.Equals(t.Status, "PENDING", StringComparison.OrdinalIgnoreCase))
            .Sum(t => t.AmountPaid ?? 0m);
        public int NetDocumentDelta => Transactions
            .Where(t => !string.Equals(t.Status, "REJECTED", StringComparison.OrdinalIgnoreCase))
            .Sum(t => t.DocumentDelta);
    }
}