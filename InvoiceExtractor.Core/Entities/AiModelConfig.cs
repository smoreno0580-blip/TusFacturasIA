namespace InvoiceExtractor.Core.Entities
{
    public class AiModelConfig
    {
        public int Id { get; set; }
        public string Provider { get; set; } = "GROQ";
        public string EndpointUrl { get; set; } = "https://api.groq.com/openai/v1/chat/completions";
        public string ModelCode { get; set; } = "qwen/qwen3.8-27b";
        public string DisplayName { get; set; } = string.Empty;
        public string Purpose { get; set; } = "INVOICE_EXTRACTION";
        public string? ApiKey { get; set; }
        public decimal Temperature { get; set; } = 0.10m;
        public int MaxOutputTokens { get; set; } = 2000;
        public int SortOrder { get; set; } = 1;
        public bool IsEnabled { get; set; } = true;
        public bool IsDefault { get; set; }
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}