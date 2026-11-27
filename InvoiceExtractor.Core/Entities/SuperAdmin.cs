namespace InvoiceExtractor.Core.Entities
{
    public class SuperAdmin
    {
        public int Id { get; set; }
        public string? Email { get; set; }
        public int? AccountId { get; set; }
        public string? FullName { get; set; }
        public bool IsActive { get; set; } = true;
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}