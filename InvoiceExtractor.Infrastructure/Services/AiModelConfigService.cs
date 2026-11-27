using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace InvoiceExtractor.Infrastructure.Services
{
    public class AiModelConfigService
    {
        public const string DefaultProvider = "GROQ";
        public const string DefaultEndpointUrl = "https://api.groq.com/openai/v1/chat/completions";
        public const string DefaultModelCode = "qwen/qwen3.8-27b";
        public const decimal DefaultTemperature = 0.10m;
        public const int DefaultMaxOutputTokens = 2000;
        public const string DefaultGroqApiKey = "";

        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;

        public AiModelConfigService(AppDbContext context, IConfiguration configuration)
        {
            _context = context;
            _configuration = configuration;
        }

        public string GetFallbackApiKey()
        {
            return _configuration["Groq:ApiKey"]
                ?? _configuration["GroqApiKey"]
                ?? DefaultGroqApiKey;
        }

        public string ResolveApiKey(AiModelConfig? config)
        {
            if (config != null && !string.IsNullOrWhiteSpace(config.ApiKey))
                return config.ApiKey.Trim();

            // Si el modelo pertenece a otro proveedor (ej. GOOGLE_GEMINI), no usar la clave de Groq por defecto
            if (config != null && !string.Equals(config.Provider, DefaultProvider, StringComparison.OrdinalIgnoreCase))
                return string.Empty;

            return GetFallbackApiKey();
        }

        public AiModelConfig GetFallbackConfig(string purpose = "INVOICE_EXTRACTION")
        {
            return new AiModelConfig
            {
                Provider = DefaultProvider,
                EndpointUrl = DefaultEndpointUrl,
                ModelCode = DefaultModelCode,
                DisplayName = "Qwen 3.8 27B (Groq Free Default)",
                Purpose = string.IsNullOrWhiteSpace(purpose) ? "INVOICE_EXTRACTION" : purpose.Trim().ToUpperInvariant(),
                ApiKey = GetFallbackApiKey(),
                Temperature = DefaultTemperature,
                MaxOutputTokens = DefaultMaxOutputTokens,
                SortOrder = 1,
                IsEnabled = true,
                IsDefault = true
            };
        }

        public async Task<List<AiModelConfig>> GetAllAsync()
        {
            return await _context.AiModelConfigs
                .AsNoTracking()
                .OrderByDescending(m => m.IsDefault)
                .ThenByDescending(m => m.IsEnabled)
                .ThenBy(m => m.SortOrder)
                .ThenBy(m => m.Id)
                .ToListAsync();
        }

        public async Task<List<AiModelConfig>> GetEnabledModelsAsync(string purpose = "INVOICE_EXTRACTION")
        {
            var normalizedPurpose = string.IsNullOrWhiteSpace(purpose)
                ? "INVOICE_EXTRACTION"
                : purpose.Trim().ToUpperInvariant();

            var list = await _context.AiModelConfigs
                .AsNoTracking()
                .Where(m => m.IsEnabled && m.Purpose.ToUpper() == normalizedPurpose)
                .OrderByDescending(m => m.IsDefault)
                .ThenBy(m => m.SortOrder)
                .ThenBy(m => m.Id)
                .ToListAsync();

            if (list.Count == 0)
            {
                list.Add(GetFallbackConfig(normalizedPurpose));
            }

            return list;
        }

        public async Task<AiModelConfig> GetDefaultOrFallbackAsync(string purpose = "INVOICE_EXTRACTION")
        {
            var models = await GetEnabledModelsAsync(purpose);
            return models.FirstOrDefault() ?? GetFallbackConfig(purpose);
        }

        public async Task<(bool Ok, string Error)> UpsertAsync(
            int? id,
            string provider,
            string? endpointUrl,
            string modelCode,
            string displayName,
            string purpose,
            string? apiKey,
            bool clearApiKey,
            decimal temperature,
            int maxOutputTokens,
            int sortOrder,
            bool isEnabled,
            bool setAsDefault,
            string? notes)
        {
            var cleanProvider = string.IsNullOrWhiteSpace(provider) ? DefaultProvider : provider.Trim().ToUpperInvariant();
            var cleanEndpoint = string.IsNullOrWhiteSpace(endpointUrl) ? DefaultEndpointUrl : endpointUrl.Trim();
            var cleanCode = modelCode?.Trim() ?? string.Empty;
            var cleanDisplayName = displayName?.Trim() ?? string.Empty;
            var cleanPurpose = string.IsNullOrWhiteSpace(purpose) ? "INVOICE_EXTRACTION" : purpose.Trim().ToUpperInvariant();

            if (string.IsNullOrWhiteSpace(cleanCode))
                return (false, "El código del modelo es obligatorio (ej. qwen/qwen3.8-27b).");

            if (string.IsNullOrWhiteSpace(cleanDisplayName))
                return (false, "El nombre visible del modelo es obligatorio.");

            if (temperature < 0m || temperature > 2m)
                return (false, "La temperatura debe estar entre 0.00 y 2.00.");

            if (maxOutputTokens < 64 || maxOutputTokens > 65536)
                return (false, "MaxOutputTokens debe estar entre 64 y 65536.");

            var nowUtc = DateTime.UtcNow;
            AiModelConfig entity;

            if (id.HasValue && id.Value > 0)
            {
                entity = await _context.AiModelConfigs.FirstOrDefaultAsync(m => m.Id == id.Value);
                if (entity == null)
                    return (false, "El modelo seleccionado no existe.");

                entity.Provider = cleanProvider;
                entity.EndpointUrl = cleanEndpoint;
                entity.ModelCode = cleanCode;
                entity.DisplayName = cleanDisplayName;
                entity.Purpose = cleanPurpose;

                if (clearApiKey)
                {
                    entity.ApiKey = null;
                }
                else if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    entity.ApiKey = apiKey.Trim();
                }

                entity.Temperature = temperature;
                entity.MaxOutputTokens = maxOutputTokens;
                entity.SortOrder = sortOrder;
                entity.IsEnabled = isEnabled;
                entity.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
                entity.UpdatedAt = nowUtc;
            }
            else
            {
                var duplicate = await _context.AiModelConfigs.AnyAsync(m =>
                    m.Provider.ToLower() == cleanProvider.ToLower() &&
                    m.ModelCode.ToLower() == cleanCode.ToLower() &&
                    m.Purpose.ToLower() == cleanPurpose.ToLower());

                if (duplicate)
                    return (false, "Ya existe un modelo con ese proveedor, código y propósito.");

                entity = new AiModelConfig
                {
                    Provider = cleanProvider,
                    EndpointUrl = cleanEndpoint,
                    ModelCode = cleanCode,
                    DisplayName = cleanDisplayName,
                    Purpose = cleanPurpose,
                    ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim(),
                    Temperature = temperature,
                    MaxOutputTokens = maxOutputTokens,
                    SortOrder = sortOrder,
                    IsEnabled = isEnabled,
                    IsDefault = false,
                    Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                    CreatedAt = nowUtc,
                    UpdatedAt = nowUtc
                };

                _context.AiModelConfigs.Add(entity);
            }

            await _context.SaveChangesAsync();

            if (setAsDefault && entity.IsEnabled)
            {
                await SetDefaultAsync(entity.Id);
            }

            return (true, string.Empty);
        }

        public async Task<(bool Ok, string Error)> SetDefaultAsync(int id)
        {
            var target = await _context.AiModelConfigs.FirstOrDefaultAsync(m => m.Id == id);
            if (target == null)
                return (false, "Modelo no encontrado.");

            if (!target.IsEnabled)
                return (false, "Activa el modelo antes de marcarlo como predeterminado.");

            var samePurposeModels = await _context.AiModelConfigs
                .Where(m => m.Purpose.ToUpper() == target.Purpose.ToUpper())
                .ToListAsync();

            foreach (var m in samePurposeModels)
            {
                m.IsDefault = (m.Id == target.Id);
                m.UpdatedAt = DateTime.UtcNow;
            }

            await _context.SaveChangesAsync();
            return (true, string.Empty);
        }

        public async Task ToggleEnabledAsync(int id)
        {
            var target = await _context.AiModelConfigs.FirstOrDefaultAsync(m => m.Id == id);
            if (target == null) return;

            target.IsEnabled = !target.IsEnabled;
            if (!target.IsEnabled)
            {
                target.IsDefault = false;
            }
            target.UpdatedAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();
        }
    }
}