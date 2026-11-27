namespace InvoiceExtractor.Core.DTOs
{
    public class SubscriptionQuotaDto
    {
        public string PlanName { get; set; } = "Plan Free";
        public bool IsUnlimited { get; set; }
        public int? MonthlyLimit { get; set; }
        public int UsedThisMonth { get; set; }
        public int ExtraCreditsBalance { get; set; }
        public int TotalAvailable { get; set; }

        public int RemainingThisMonth => IsUnlimited
            ? int.MaxValue
            : Math.Max(0, TotalAvailable);
    }
}