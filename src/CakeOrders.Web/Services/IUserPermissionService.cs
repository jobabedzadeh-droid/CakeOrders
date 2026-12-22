namespace CakeOrders.Web.Services;

public sealed class UserPermissionSnapshot
{
    public string? UserId { get; init; }
    public string DisplayName { get; init; } = "کاربر";
    public string RoleTitle { get; init; } = "کارشناس سفارش";
    public bool IsAuthenticated { get; init; }
    public bool IsAdmin { get; init; }
    public bool IsOrderManager { get; init; }
    public bool IsWorkshopMember { get; init; }
    public long? WorkshopId { get; init; }

    public bool IsOperator => IsAuthenticated && !IsWorkshopMember && (!IsOrderManager || IsAdmin);
    public bool CanManageUsers => IsAdmin;
    public bool CanManageSettings => IsAdmin || IsOrderManager;
    public bool CanManageSystemSettings => IsAdmin;

    public bool CanCancelOrders { get; init; }
    public bool CanEditOrders { get; init; }
    public bool CanViewReports { get; init; }
    public bool CanManageCustomers { get; init; }
    public bool CanPrintOrderSlip { get; init; }
    public bool CanManuallyConfirmOrders { get; init; }
}

public interface IUserPermissionService
{
    Task<UserPermissionSnapshot> GetCurrentAsync(CancellationToken cancellationToken = default);
}
