namespace NileShop.ViewModels;

public sealed record ContentManagerRow(string Id, string Email, bool EmailConfirmed);

public sealed record ContentManagersViewModel(IReadOnlyList<ContentManagerRow> Managers);
