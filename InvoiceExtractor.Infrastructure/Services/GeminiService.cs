using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using InvoiceExtractor.Core.DTOs;
using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using Microsoft.Extensions.Logging;
using PDFtoImage;
using SkiaSharp;
using UglyToad.PdfPig;

namespace InvoiceExtractor.Infrastructure.Services
{
    public class GeminiService : IOpenAiService
    {
        private readonly HttpClient _httpClient;
        private readonly AiModelConfigService _aiModelConfigService;
        private readonly ILogger<GeminiService> _logger;

        public GeminiService(
            AiModelConfigService aiModelConfigService,
            ILogger<GeminiService> logger)
        {
            _httpClient = new HttpClient();
            _aiModelConfigService = aiModelConfigService;
            _logger = logger;
        }

        public async Task<InvoiceExtractionResultDto?> ExtractInvoiceDataAsync(Stream fileStream, string contentType)
        {
            try
            {
                var candidateModels = await _aiModelConfigService.GetEnabledModelsAsync("INVOICE_EXTRACTION");
                if (candidateModels.Count == 0)
                {
                    candidateModels.Add(_aiModelConfigService.GetFallbackConfig("INVOICE_EXTRACTION"));
                }

                using var memoryStream = new MemoryStream();
                await fileStream.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                var isPdf = (!string.IsNullOrEmpty(contentType) && contentType.Contains("pdf", StringComparison.OrdinalIgnoreCase))
                            || IsPdfHeader(memoryStream);

                memoryStream.Position = 0;

                var jsonSchemaInstructions = """
Return ONLY a valid JSON object (no markdown, no explanations, no ```json fences) with the extracted invoice data.
Use EXACTLY these snake_case keys:
"supplier_name", "supplier_tax_id", "invoice_number", "issue_date", "subtotal", "tax_amount", "total_amount", "currency", "line_items".

Strict rules:
- Numeric fields ("subtotal", "tax_amount", "total_amount", and inside each item of "line_items": "quantity", "unit_price", "total") MUST ALWAYS be decimal numbers without thousands commas or currency symbols (e.g., 3185.00, 222.95, 3407.95). If there is no tax, use 0.00.
- Field mapping:
  - "supplier_name": vendor or issuer name (e.g., "GREEN TREE CONSULTING S.A.").
  - "supplier_tax_id": vendor tax ID / RUC / NIT (e.g., "155663261-2-2018").
  - "invoice_number": invoice number (e.g., "0000000150").
  - "issue_date": issue date formatted as "YYYY-MM-DD" (e.g., convert "01/10/2026" or "02-09-2021" to "2026-10-01" or "2021-09-02").
  - "subtotal": subtotal / net total before tax.
  - "tax_amount": tax / IVA / ITBMS amount.
  - "total_amount": grand total / total payable with tax.
  - "currency": invoice currency code (e.g., "USD", "PAB").
  - "line_items": array of items with {"description": "", "quantity": 0, "unit_price": 0.00, "total": 0.00}. If no line items are listed, use [].

Exact JSON structure:
{
  "supplier_name": "",
  "supplier_tax_id": "",
  "invoice_number": "",
  "issue_date": "YYYY-MM-DD",
  "subtotal": 0.00,
  "tax_amount": 0.00,
  "total_amount": 0.00,
  "currency": "USD",
  "line_items": [
    {
      "description": "",
      "quantity": 1,
      "unit_price": 0.00,
      "total": 0.00
    }
  ]
}
""";

                string? extractedPdfText = null;
                string? imageMimeType = null;
                string? imageBase64 = null;

                if (isPdf)
                {
                    extractedPdfText = ExtractTextFromPdf(memoryStream);
                    if (string.IsNullOrWhiteSpace(extractedPdfText))
                    {
                        _logger.LogWarning("El PDF no contiene texto extraíble; convirtiendo página a imagen para visión.");
                        memoryStream.Position = 0;
                        imageBase64 = RenderFirstPageToBase64Png(memoryStream);
                        imageMimeType = "image/png";

                        if (string.IsNullOrEmpty(imageBase64))
                        {
                            _logger.LogError("No se pudo renderizar el PDF a imagen.");
                            return null;
                        }
                    }
                }
                else
                {
                    imageBase64 = Convert.ToBase64String(memoryStream.ToArray());
                    imageMimeType = (contentType?.ToLower()) switch
                    {
                        "image/png" => "image/png",
                        "image/webp" => "image/webp",
                        _ => "image/jpeg"
                    };
                }

                var requiresVision = string.IsNullOrWhiteSpace(extractedPdfText);

                // Fallback en cadena sobre todos los modelos habilitados ordenados por prioridad
                for (int i = 0; i < candidateModels.Count; i++)
                {
                    var modelConfig = candidateModels[i];
                    var hasNextModel = i < candidateModels.Count - 1;

                    var apiKey = _aiModelConfigService.ResolveApiKey(modelConfig);
                    var endpointUrl = string.IsNullOrWhiteSpace(modelConfig.EndpointUrl)
                        ? AiModelConfigService.DefaultEndpointUrl
                        : modelConfig.EndpointUrl.Trim();
                    var modelCode = string.IsNullOrWhiteSpace(modelConfig.ModelCode)
                        ? AiModelConfigService.DefaultModelCode
                        : modelConfig.ModelCode.Trim();
                    var temperature = (double)modelConfig.Temperature;
                    var maxTokens = modelConfig.MaxOutputTokens > 0
                        ? modelConfig.MaxOutputTokens
                        : AiModelConfigService.DefaultMaxOutputTokens;

                    if (string.IsNullOrWhiteSpace(apiKey))
                    {
                        _logger.LogWarning(
                            "El modelo {ModelCode} ({Provider}) no tiene API Key configurada. Saltando al siguiente...",
                            modelCode,
                            modelConfig.Provider);
                        continue;
                    }

                    // Los modelos openai/gpt-oss-* en Groq son solo de texto (no soportan image_url)
                    if (requiresVision && modelCode.StartsWith("openai/gpt-oss", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogInformation("Saltando {ModelCode} porque la factura requiere visión (imagen/PDF escaneado).", modelCode);
                        continue;
                    }

                    if (!Uri.TryCreate(endpointUrl, UriKind.Absolute, out var endpoint))
                    {
                        _logger.LogWarning("URI inválida en modelo {ModelCode}: {EndpointUrl}. Saltando al siguiente.", modelCode, endpointUrl);
                        continue;
                    }

                    // Para openai/gpt-oss-* aseguramos al menos 3000 tokens y omitimos response_format estricto
                    // para evitar el error json_validate_failed de Groq cuando el modelo razona antes de responder.
                    var isGptOss = modelCode.StartsWith("openai/gpt-oss", StringComparison.OrdinalIgnoreCase);
                    var effectiveMaxTokens = isGptOss ? Math.Max(maxTokens, 3000) : maxTokens;

                    object requestBody;
                    if (!requiresVision)
                    {
                        var promptText = $"{jsonSchemaInstructions}\n\nInvoice text:\n{extractedPdfText}";
                        requestBody = isGptOss
                            ? new
                            {
                                model = modelCode,
                                messages = new[] { new { role = "user", content = promptText } },
                                temperature,
                                max_tokens = effectiveMaxTokens
                            }
                            : new
                            {
                                model = modelCode,
                                messages = new[] { new { role = "user", content = promptText } },
                                temperature,
                                max_tokens = effectiveMaxTokens,
                                response_format = new { type = "json_object" }
                            };
                    }
                    else
                    {
                        requestBody = BuildVisionRequestBody(modelCode, temperature, effectiveMaxTokens, jsonSchemaInstructions, imageMimeType!, imageBase64!);
                    }

                    // Si el archivo requiere visión y es el único modelo multimodal activo, permitimos 1 reintento ante HTTP 429
                    var maxAttemptsForThisModel = requiresVision ? 2 : 1;

                    for (int attempt = 1; attempt <= maxAttemptsForThisModel; attempt++)
                    {
                        try
                        {
                            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
                            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

                            var jsonPayload = JsonSerializer.Serialize(requestBody);
                            httpRequest.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                            var response = await _httpClient.SendAsync(httpRequest);
                            var responseString = await response.Content.ReadAsStringAsync();

                            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < maxAttemptsForThisModel)
                            {
                                var waitSeconds = 12;
                                if (response.Headers.RetryAfter?.Delta is TimeSpan delta && delta.TotalSeconds > 0)
                                {
                                    waitSeconds = Math.Clamp((int)Math.Ceiling(delta.TotalSeconds), 2, 16);
                                }

                                _logger.LogWarning(
                                    "Rate limit (429) en modelo multimodal {ModelCode}. Esperando {WaitSeconds}s para reintentar...",
                                    modelCode,
                                    waitSeconds);

                                await Task.Delay(TimeSpan.FromSeconds(waitSeconds));
                                continue;
                            }

                            if (!response.IsSuccessStatusCode)
                            {
                                _logger.LogWarning(
                                    "Modelo {ModelCode} ({Provider}) respondió HTTP {StatusCode}. {NextAction} Detalle: {Response}",
                                    modelCode,
                                    modelConfig.Provider,
                                    (int)response.StatusCode,
                                    hasNextModel ? "Intentando con el siguiente modelo en fallback..." : "No quedan más modelos activos.",
                                    responseString);
                                break;
                            }

                            using var doc = JsonDocument.Parse(responseString);
                            var rawJsonText = doc.RootElement
                                .GetProperty("choices")[0]
                                .GetProperty("message")
                                .GetProperty("content")
                                .GetString();

                            if (string.IsNullOrWhiteSpace(rawJsonText))
                            {
                                _logger.LogWarning("Modelo {ModelCode} devolvió respuesta vacía. Probando siguiente modelo...", modelCode);
                                break;
                            }

                            var cleanedJson = ExtractPureJsonObject(rawJsonText);
                            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                            var dto = JsonSerializer.Deserialize<InvoiceExtractionResultDto>(cleanedJson, options);

                            if (dto == null)
                            {
                                _logger.LogWarning("No se pudo deserializar JSON devuelto por {ModelCode}. Probando siguiente modelo...", modelCode);
                                break;
                            }

                            dto.IssueDate = NormalizeIssueDateUtcString(dto.IssueDate);
                            _logger.LogInformation("Factura extraída exitosamente usando el modelo {ModelCode} (Orden #{SortOrder}).", modelCode, modelConfig.SortOrder);
                            return dto;
                        }
                        catch (Exception modelEx)
                        {
                            _logger.LogWarning(
                                modelEx,
                                "Fallo al invocar el modelo {ModelCode}. {NextAction}",
                                modelCode,
                                hasNextModel ? "Intentando fallback..." : "Sin más modelos disponibles.");
                            break;
                        }
                    }
                }

                _logger.LogError("Todos los modelos de IA configurados fallaron al procesar la factura.");
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Excepción crítica al procesar la factura con IA");
                return null;
            }
        }

        private static string ExtractPureJsonObject(string rawText)
        {
            var cleaned = rawText.Replace("```json", "").Replace("```", "").Trim();
            var firstBrace = cleaned.IndexOf('{');
            var lastBrace = cleaned.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                return cleaned.Substring(firstBrace, lastBrace - firstBrace + 1);
            }
            return cleaned;
        }

        private static object BuildVisionRequestBody(
            string modelCode,
            double temperature,
            int maxTokens,
            string promptText,
            string mimeType,
            string base64Content)
        {
            return new
            {
                model = modelCode,
                messages = new[]
                {
                    new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new
                            {
                                type = "text",
                                text = promptText
                            },
                            new
                            {
                                type = "image_url",
                                image_url = new
                                {
                                    url = $"data:{mimeType};base64,{base64Content}"
                                }
                            }
                        }
                    }
                },
                temperature,
                max_tokens = maxTokens,
                response_format = new { type = "json_object" }
            };
        }

        private static string? RenderFirstPageToBase64Png(Stream pdfStream)
        {
            using var bitmap = Conversion.ToImage(pdfStream, page: 0, leaveOpen: true);
            if (bitmap is null) return null;

            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            if (data is null) return null;

            using var pngStream = new MemoryStream();
            data.SaveTo(pngStream);
            return Convert.ToBase64String(pngStream.ToArray());
        }

        private static string NormalizeIssueDateUtcString(string? rawDate)
        {
            if (!string.IsNullOrWhiteSpace(rawDate) &&
                DateTime.TryParse(
                    rawDate,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed))
            {
                var utcDate = DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc);
                return utcDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            return DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static bool IsPdfHeader(Stream stream)
        {
            if (stream.Length < 4) return false;
            var buffer = new byte[4];
            stream.Read(buffer, 0, 4);
            return buffer[0] == 0x25 && buffer[1] == 0x50 && buffer[2] == 0x44 && buffer[3] == 0x46;
        }

        private static string ExtractTextFromPdf(Stream pdfStream)
        {
            var sb = new StringBuilder();
            using var document = PdfDocument.Open(pdfStream);

            foreach (var page in document.GetPages())
            {
                if (!string.IsNullOrWhiteSpace(page.Text))
                {
                    sb.AppendLine(page.Text);
                    continue;
                }

                if (page.Letters.Count > 0)
                {
                    var pageBuilder = new StringBuilder();
                    double? previousRight = null;
                    double? previousBottom = null;

                    foreach (var letter in page.Letters)
                    {
                        var left = letter.BoundingBox.Left;
                        var right = letter.BoundingBox.Right;
                        var bottom = letter.BoundingBox.Bottom;

                        if (previousBottom.HasValue && Math.Abs(bottom - previousBottom.Value) > 3.0)
                        {
                            pageBuilder.AppendLine();
                            previousRight = null;
                        }
                        else if (previousRight.HasValue && (left - previousRight.Value) > 1.5)
                        {
                            pageBuilder.Append(' ');
                        }

                        pageBuilder.Append(letter.Value);
                        previousRight = right;
                        previousBottom = bottom;
                    }

                    var reconstructed = pageBuilder.ToString().Trim();
                    if (!string.IsNullOrWhiteSpace(reconstructed))
                    {
                        sb.AppendLine(reconstructed);
                    }
                }
            }

            return sb.ToString();
        }
    }
}