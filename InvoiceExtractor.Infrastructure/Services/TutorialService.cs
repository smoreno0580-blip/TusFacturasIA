using InvoiceExtractor.Core.Entities;
using InvoiceExtractor.Core.Interfaces;
using InvoiceExtractor.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace InvoiceExtractor.Infrastructure.Services;

public class TutorialService : ITutorialService
{
    private readonly AppDbContext _dbContext;

    public TutorialService(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<TutorialStep>> GetActiveStepsAsync(string? role = null, string? moduleKey = null)
    {
        var query = _dbContext.TutorialSteps
            .AsNoTracking()
            .Where(s => s.IsActive);

        if (!string.IsNullOrWhiteSpace(moduleKey) && !string.Equals(moduleKey, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(s => s.ModuleKey == moduleKey);
        }

        if (!string.Equals(role, "SuperAdmin", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(role, UserRoles.Admin, StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(s => s.TargetRole == "All" || s.TargetRole == UserRoles.Admin);
            }
            else
            {
                query = query.Where(s => s.TargetRole == "All");
            }
        }

        return await query
            .OrderBy(s => s.StepOrder)
            .ThenBy(s => s.Id)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<TutorialStep>> GetAllStepsAsync()
    {
        return await _dbContext.TutorialSteps
            .AsNoTracking()
            .OrderBy(s => s.StepOrder)
            .ThenBy(s => s.Id)
            .ToListAsync();
    }

    public async Task<TutorialStep?> GetByIdAsync(int id)
    {
        return await _dbContext.TutorialSteps.FindAsync(id);
    }

    public async Task<TutorialStep> SaveStepAsync(TutorialStep step)
    {
        step.UpdatedAt = DateTime.UtcNow;

        if (step.Id == 0)
        {
            _dbContext.TutorialSteps.Add(step);
        }
        else
        {
            var existing = await _dbContext.TutorialSteps.FindAsync(step.Id);
            if (existing is null)
            {
                _dbContext.TutorialSteps.Add(step);
            }
            else
            {
                existing.ModuleKey = step.ModuleKey;
                existing.ModuleLabel = step.ModuleLabel;
                existing.StepOrder = step.StepOrder;
                existing.Title = step.Title;
                existing.Description = step.Description;
                existing.TipText = step.TipText;
                existing.TargetRoute = step.TargetRoute;
                existing.TargetRole = step.TargetRole;
                existing.IsActive = step.IsActive;
                existing.UpdatedAt = step.UpdatedAt;
            }
        }

        await _dbContext.SaveChangesAsync();
        return step;
    }

    public async Task<bool> DeleteStepAsync(int id)
    {
        var entity = await _dbContext.TutorialSteps.FindAsync(id);
        if (entity is null) return false;

        _dbContext.TutorialSteps.Remove(entity);
        await _dbContext.SaveChangesAsync();
        return true;
    }
}