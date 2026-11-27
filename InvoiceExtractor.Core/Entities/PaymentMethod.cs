using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace InvoiceExtractor.Core.Entities
{
    [Table("ie_payment_methods")]
    public class PaymentMethod
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [MaxLength(40)]
        public string Code { get; set; } = string.Empty; // BANK_TRANSFER, YAPPY, PAYPAL, CARD

        [Required]
        [MaxLength(100)]
        public string Name { get; set; } = string.Empty; // Transferencia Bancaria, Yappy, PayPal, Tarjeta

        [MaxLength(300)]
        public string Description { get; set; } = string.Empty;

        [MaxLength(1000)]
        public string Instructions { get; set; } = string.Empty; // Datos bancarios, usuario Yappy, correo PayPal, etc.

        public bool IsEnabled { get; set; } = true;

        public int SortOrder { get; set; } = 0;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}