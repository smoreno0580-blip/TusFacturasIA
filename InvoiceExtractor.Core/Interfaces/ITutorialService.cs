using InvoiceExtractor.Core.Entities;

namespace InvoiceExtractor.Core.Interfaces;

public interface ITutorialService
{
    Task<IReadOnlyList<TutorialStep>> GetActiveStepsAsync(string? role = null, string? moduleKey = null);
    Task<IReadOnlyList<TutorialStep>> GetAllStepsAsync();
    Task<TutorialStep?> GetByIdAsync(int id);
    Task<TutorialStep> SaveStepAsync(TutorialStep step);
    Task<bool> DeleteStepAsync(int id);
}