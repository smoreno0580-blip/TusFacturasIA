namespace InvoiceExtractor.Core.Entities
{
    public class SubscriptionPlan
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty; // Ej: "Plan Emprendedor", "Plan Contador Pro"
        public string Description { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public int MaxInvoicesPerMonth { get; set; }
        public bool IsActive { get; set; } = true;
    }
}