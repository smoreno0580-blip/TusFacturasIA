namespace InvoiceExtractor.Core.DTOs
{
    public class BatchProcessResultDto
    {
        public int BatchId { get; set; }
        public string ClientName { get; set; } = string.Empty;
        public DateTime BatchDate { get; set; }
        public string FolderName { get; set; } = string.Empty;
        public int TotalFiles { get; set; }
        public int SuccessCount { get; set; }
        public int FailedCount { get; set; }

        public bool CanViewCostTelemetry { get; set; }
        public decimal EstimatedCostUsd { get; set; }
        public decimal ActualCostUsd { get; set; }

        public List<BatchExceptionDto> Exceptions { get; set; } = new();
    }

    public class BatchExceptionDto
    {
        public string FileName { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
    }
}