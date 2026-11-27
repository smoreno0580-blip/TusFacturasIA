namespace InvoiceExtractor.Core.Interfaces
{
    public interface ICurrentUserService
    {
        int UserId { get; }
        int AccountId { get; }
        string Role { get; }
        bool IsAuthenticated { get; }
        bool IsAdmin { get; }
    }
}