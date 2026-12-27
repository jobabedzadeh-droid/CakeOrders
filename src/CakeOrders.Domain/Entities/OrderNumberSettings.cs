namespace CakeOrders.Domain.Entities;

public enum OrderNumberReset
{
    Daily = 1,
    Monthly = 2,
    Yearly = 3,
}

public sealed class OrderNumberSettings
{
    public const int SettingsId = 1;
    public const int MaxPatternLength = 100;
    public const int MaxNumberLength = 32;

    public int Id { get; set; } = SettingsId;
    public string Pattern { get; set; } = "SP-{Date}-{Seq}";
    public OrderNumberReset CounterReset { get; set; } = OrderNumberReset.Daily;
    public int MinimumDigits { get; set; } = 3;
}

public sealed class OrderNumberCounter
{
    public string PeriodKey { get; set; } = string.Empty;
    public int LastValue { get; set; }
}
