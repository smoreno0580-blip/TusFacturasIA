namespace InvoiceExtractor.Core.DTOs
{
    public class BatchObservationDto
    {
        public string Severity { get; set; } = "WARNING"; // INFO | WARNING | ERROR
        public string Code { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? FileName { get; set; }
        public string? InvoiceNumber { get; set; }
        public string? SupplierName { get; set; }
        public int? InvoiceId { get; set; }
    }
}