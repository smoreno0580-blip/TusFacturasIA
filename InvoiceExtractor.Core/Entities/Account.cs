namespace InvoiceExtractor.Core.Entities
{
    public class Account
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? TaxId { get; set; }
        public string? Phone { get; set; }
        public string? Address { get; set; }
        public string? LogoPath { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }

        public List<User> Users { get; set; } = new();
        public List<Client> Clients { get; set; } = new();
        public List<InvoiceBatch> Batches { get; set; } = new();
        public List<Invoice> Invoices { get; set; } = new();
    }

    public class Client
    {
        public int Id { get; set; }
        public int AccountId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? TaxId { get; set; }
        public string? ContactEmail { get; set; }
        public string? Phone { get; set; }
        public string? Notes { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public Account? Account { get; set; }
        public List<InvoiceBatch> Batches { get; set; } = new();
    }

    public class DocumentPack
    {
        public int Id { get; set; }
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int DocumentCredits { get; set; }
        public decimal Price { get; set; }
        public int SortOrder { get; set; } = 1;
        public bool IsEnabled { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public class AccountDocumentCredit
    {
        public int Id { get; set; }
        public int AccountId { get; set; }
        public int Balance { get; set; }
        public int TotalPurchased { get; set; }
        public int TotalConsumed { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    public class CreditTransaction
    {
        public int Id { get; set; }
        public int AccountId { get; set; }
        public string TransactionType { get; set; } = string.Empty; // "PACK_PURCHASE", "PLAN_SUBSCRIPTION", "CONSUMPTION"
        public int DocumentDelta { get; set; }
        public decimal? AmountPaid { get; set; }
        public string? PaymentMethodName { get; set; }
        public string? PaymentReference { get; set; }
        public int? BatchId { get; set; }
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Flujo de aprobación por SuperAdmin
        public string Status { get; set; } = "PENDING"; // "PENDING", "APPROVED", "REJECTED"
        public string? TargetPlanName { get; set; }
        public string? ReviewedByEmail { get; set; }
        public DateTime? ReviewedAt { get; set; }
    }
}