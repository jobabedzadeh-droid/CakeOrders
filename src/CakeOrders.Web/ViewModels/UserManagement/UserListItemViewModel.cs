namespace CakeOrders.Web.ViewModels.UserManagement;

public sealed class UserListItemViewModel
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? PhoneNumber { get; set; }
    public string Role { get; set; } = string.Empty;
    public string RoleCode { get; set; } = string.Empty;
    public bool IsWorkshopMember { get; set; }
    public bool IsActive { get; set; }
    public bool CanManageThisAccount { get; set; }
    public List<string> PermissionBadges { get; set; } = new();
    public DateTime CreatedAtUtc { get; set; }
}
