namespace CakeOrders.Infrastructure.Identity;

public static class AppRoles
{
    public const string SuperAdmin = "SuperAdmin";
    public const string Admin = "Admin";
    public const string OrderManager = "OrderManager";
    public const string User = "User";

    public const string OperatorRoles = $"{Admin},{OrderManager},{User}";
    public const string EntryRoles = $"{Admin},{User}";
    public const string ManagementRoles = $"{Admin},{OrderManager}";

    public static string GetTitle(string? role, bool isWorkshopMember = false) => role switch
    {
        SuperAdmin => "سوپر ادمین",
        Admin => "ادمین",
        OrderManager => "مسئول سفارشات",
        User when isWorkshopMember => "عضو کارگاه",
        User => "کارشناس سفارش",
        _ => role ?? "نامشخص"
    };
}
