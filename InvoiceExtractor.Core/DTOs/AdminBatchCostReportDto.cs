using InvoiceExtractor.Core.Entities;

namespace InvoiceExtractor.Core.DTOs
{
    public class AdminBatchCostItemDto
    {
        public int BatchId { get; set; }
        public int? AccountId { get; set; }
        public string AccountName { get; set; } = "Sin cuenta";
        public string ClientName { get; set; } = string.Empty;
        public string FolderName { get; set; } = string.Empty;
        public DateTime BatchDate { get; set; }
        public DateTime CreatedAt { get; set; }
        public int TotalFiles { get; set; }
        public int SuccessCount { get; set; }
        public int FailedCount { get; set; }
        public decimal EstimatedCostUsd { get; set; }
        public decimal ActualCostUsd { get; set; }
    }

    public class AdminBatchCostReportDto
    {
        public int? SelectedAccountId { get; set; }
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }

        public List<Account> Accounts { get; set; } = new();
        public List<AdminBatchCostItemDto> Batches { get; set; } = new();

        public int TotalBatches => Batches.Count;
        public int TotalFiles => Batches.Sum(b => b.TotalFiles);
        public int TotalSuccess => Batches.Sum(b => b.SuccessCount);
        public int TotalFailed => Batches.Sum(b => b.FailedCount);
        public decimal TotalEstimatedCostUsd => Math.Round(Batches.Sum(b => b.EstimatedCostUsd), 6);
        public decimal TotalActualCostUsd => Math.Round(Batches.Sum(b => b.ActualCostUsd), 6);
    }
}