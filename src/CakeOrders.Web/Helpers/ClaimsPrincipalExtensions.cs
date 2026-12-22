using System.Security.Claims;
using CakeOrders.Web.Identity;

namespace CakeOrders.Web.Helpers;

public static class ClaimsPrincipalExtensions
{
    public static string GetDisplayName(this ClaimsPrincipal? principal)
    {
        if (principal is null)
            return "کاربر";

        var displayName = principal.FindFirstValue(AppClaimsPrincipalFactory.DisplayNameClaimType);
        if (!string.IsNullOrWhiteSpace(displayName))
            return displayName.Trim();

        if (!string.IsNullOrWhiteSpace(principal.Identity?.Name))
            return principal.Identity.Name;

        return "کاربر";
    }

    public static string GetDisplayInitial(this ClaimsPrincipal? principal)
    {
        var name = principal.GetDisplayName();
        return string.IsNullOrWhiteSpace(name) ? "ک" : name[0].ToString();
    }
}
