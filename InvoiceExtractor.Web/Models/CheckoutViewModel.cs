using InvoiceExtractor.Core.Entities;

namespace InvoiceExtractor.Web.Models
{
    public class CheckoutViewModel
    {
        public string PurchaseType { get; set; } = "PLAN"; // "PLAN" | "PACK"
        public string SelectedPlan { get; set; } = "Plan PyME";
        public decimal Price { get; set; }
        public string QuotaSummary { get; set; } = string.Empty;

        public string? SelectedPackCode { get; set; }
        public List<DocumentPack> DocumentPacks { get; set; } = new();
        public int ExtraCreditsBalance { get; set; }

        public List<PaymentMethod> PaymentMethods { get; set; } = new();
        public int? SelectedPaymentMethodId { get; set; }
        public string? PaymentReference { get; set; }
    }
}