namespace CakeOrders.Domain.Entities;

public sealed class Branch
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Address { get; set; }

    public bool? PayAtRahkaranCashier { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public ICollection<CashRegister> CashRegisters { get; set; } = new List<CashRegister>();

    public ICollection<Workshop> Workshops { get; set; } = new List<Workshop>();

    public ICollection<Order> ProductionOrders { get; set; } = new List<Order>();

    public ICollection<ProductWorkshopRouting> ProductWorkshopRoutings { get; set; } = new List<ProductWorkshopRouting>();

    public ICollection<ProductionTask> ProductionTasks { get; set; } = new List<ProductionTask>();
}
