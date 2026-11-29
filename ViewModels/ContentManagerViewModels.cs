namespace NileShop.ViewModels;

public sealed record ContentManagerRow(string Id, string Email, bool EmailConfirmed);

public sealed record ContentManagersViewModel(IReadOnlyList<ContentManagerRow> Managers);

public sealed record ContentManagerActivityViewModel(string Id, string Email, bool EmailConfirmed,
    IReadOnlyList<NileShop.Models.AuditLog> Logs, int Page, int TotalPages, int Total);
