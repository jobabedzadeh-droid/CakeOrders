namespace CakeOrders.Web.Services;

internal static class EmployeeOrderDiscount
{
    internal const decimal Rate = 0.05m;

    internal static decimal Calculate(decimal gross, bool eligible) =>
        eligible ? Math.Round(gross * Rate, 0, MidpointRounding.AwayFromZero) : 0m;
}
