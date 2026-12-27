using System.Security.Claims;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Services;

public sealed class UserPermissionService(
    CakeOrdersDbContext db,
    IHttpContextAccessor httpContextAccessor) : IUserPermissionService
{
    private const string CacheKey = "__CakeOrders_UserPermissionSnapshot";

    public async Task<UserPermissionSnapshot> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        var httpContext = httpContextAccessor.HttpContext;
        if (httpContext?.Items.TryGetValue(CacheKey, out var cached) == true &&
            cached is UserPermissionSnapshot snapshot)
        {
            return snapshot;
        }

        var principal = httpContext?.User;
        if (principal?.Identity?.IsAuthenticated != true)
            return new UserPermissionSnapshot();

        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return new UserPermissionSnapshot();

        var user = await db.Users
            .AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(x => new
            {
                x.Id,
                x.DisplayName,
                x.UserName,
                x.IsActive,
                x.WorkshopId,
                x.WorkshopRole,
                x.CanManuallyConfirmOrders,
                x.CanCancelOrders,
                x.CanEditOrders,
                x.CanViewReports,
                x.CanManageCustomers,
                x.CanPrintOrderSlip
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (user is null || !user.IsActive)
            return new UserPermissionSnapshot();

        var isAdmin = principal.IsInRole(AppRoles.Admin);
        var isOrderManager = principal.IsInRole(AppRoles.OrderManager);
        var isWorkshopMember = !isAdmin && !isOrderManager && user.WorkshopId.HasValue;
        var hasManagementPowers = isAdmin || isOrderManager;

        var displayName = !string.IsNullOrWhiteSpace(user.DisplayName)
            ? user.DisplayName.Trim()
            : (user.UserName ?? "کاربر");

        var roleTitle = isAdmin
            ? AppRoles.GetTitle(principal.IsInRole(AppRoles.SuperAdmin) ? AppRoles.SuperAdmin : AppRoles.Admin)
            : isOrderManager
                ? AppRoles.GetTitle(AppRoles.OrderManager)
                : AppRoles.GetTitle(AppRoles.User, isWorkshopMember);

        var result = new UserPermissionSnapshot
        {
            UserId = user.Id,
            DisplayName = displayName,
            RoleTitle = roleTitle,
            IsAuthenticated = true,
            IsAdmin = isAdmin,
            IsOrderManager = isOrderManager,
            IsWorkshopMember = isWorkshopMember,
            WorkshopId = isWorkshopMember ? user.WorkshopId : null,
            CanCancelOrders = isAdmin || (!isOrderManager && !isWorkshopMember && user.CanCancelOrders),
            CanEditOrders = isAdmin || (!isOrderManager && !isWorkshopMember && user.CanEditOrders),
            CanViewReports = hasManagementPowers || (!isWorkshopMember && user.CanViewReports),
            CanManageCustomers = hasManagementPowers || (!isWorkshopMember && user.CanManageCustomers),
            CanPrintOrderSlip = hasManagementPowers || (!isWorkshopMember && user.CanPrintOrderSlip),
            CanManuallyConfirmOrders = isAdmin || (!isOrderManager && !isWorkshopMember && user.CanManuallyConfirmOrders)
        };

        if (httpContext is not null)
            httpContext.Items[CacheKey] = result;

        return result;
    }
}
