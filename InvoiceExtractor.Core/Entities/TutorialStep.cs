namespace InvoiceExtractor.Core.Entities;

public class TutorialStep
{
    public int Id { get; set; }
    public string ModuleKey { get; set; } = "BatchInvoices";
    public string ModuleLabel { get; set; } = "Lotes e Informes";
    public int StepOrder { get; set; } = 1;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? TipText { get; set; }
    public string? TargetRoute { get; set; } = "/BatchInvoices";
    public string TargetRole { get; set; } = "All"; // All, Admin, SuperAdmin
    public bool IsActive { get; set; } = true;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}