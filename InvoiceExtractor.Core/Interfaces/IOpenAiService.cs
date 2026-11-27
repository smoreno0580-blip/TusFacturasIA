using InvoiceExtractor.Core.DTOs;

namespace InvoiceExtractor.Core.Interfaces
{
    public interface IOpenAiService
    {
        Task<InvoiceExtractionResultDto?> ExtractInvoiceDataAsync(Stream fileStream, string contentType);
    }
}