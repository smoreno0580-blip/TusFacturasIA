using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OpenAI.Chat;
using InvoiceExtractor.Core.DTOs;
using InvoiceExtractor.Core.Interfaces;

namespace InvoiceExtractor.Infrastructure.Services
{
    public class OpenAiService : IOpenAiService
    {
        private readonly ChatClient _chatClient;
        private readonly ILogger<OpenAiService> _logger;

        public OpenAiService(IConfiguration config, ILogger<OpenAiService> logger)
        {
            _logger = logger;
            var apiKey = config["OpenAI:ApiKey"] ?? string.Empty;
            _chatClient = new ChatClient(model: "gpt-4o", apiKey: apiKey);
        }

        public async Task<InvoiceExtractionResultDto?> ExtractInvoiceDataAsync(Stream fileStream, string contentType)
        {
            try
            {
                using var ms = new MemoryStream();
                await fileStream.CopyToAsync(ms);
                byte[] bytes = ms.ToArray();

                var binaryData = BinaryData.FromBytes(bytes);

                var messages = new List<ChatMessage>
                {
                    new SystemChatMessage("Eres un asistente contable experto. Extrae los datos de la factura en formato JSON estricto."),
                    new UserChatMessage(
                        ChatMessageContentPart.CreateTextPart("Analiza la siguiente factura y extrae los campos requeridos."),
                        ChatMessageContentPart.CreateImagePart(binaryData, contentType)
                    )
                };

                var options = new ChatCompletionOptions
                {
                    ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                        jsonSchemaFormatName: "invoice_extraction",
                        jsonSchema: BinaryData.FromString(@"
                        {
                          ""type"": ""object"",
                          ""properties"": {
                            ""supplier_name"": { ""type"": ""string"" },
                            ""supplier_tax_id"": { ""type"": ""string"" },
                            ""invoice_number"": { ""type"": ""string"" },
                            ""issue_date"": { ""type"": ""string"" },
                            ""subtotal"": { ""type"": ""number"" },
                            ""tax_amount"": { ""type"": ""number"" },
                            ""total_amount"": { ""type"": ""number"" },
                            ""currency"": { ""type"": ""string"" }
                          },
                          ""required"": [""supplier_name"", ""invoice_number"", ""subtotal"", ""tax_amount"", ""total_amount""],
                          ""additionalProperties"": false
                        }")
                    )
                };

                ChatCompletion completion = await _chatClient.CompleteChatAsync(messages, options);
                return JsonSerializer.Deserialize<InvoiceExtractionResultDto>(completion.Content[0].Text);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error procesando factura en OpenAI.");
                return null;
            }
        }
    }
}