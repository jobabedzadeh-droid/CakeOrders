namespace CakeOrders.Infrastructure.Rahkaran;

public sealed class RahkaranOptions
{
    public const string SectionName = "Rahkaran";

    public string ServiceBaseUrl { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string MachineName { get; set; } = "IT-ADMIN";
    public int TimeoutSeconds { get; set; } = 30;
    public bool Enabled { get; set; }
    public bool MasterDataEnabled { get; set; }
    public bool SalesRequestDispatchEnabled { get; set; }

    // Retail API (SalesOrderService.svc/saveSalesOrder) defaults verified live on padidehcnf.rahkaran.ir
    public bool UseRetailSalesOrderApi { get; set; } = true;
    public bool RetailAutoCreateCustomer { get; set; } = true;
    public long RetailDocumentPatternId { get; set; } = 4;
    public int RetailDocumentType { get; set; } = 2;
    public long RetailInvoicePatternId { get; set; } = 1;
    public long RetailSettlementPolicyId { get; set; } = 2;
    public long RetailLoyaltyProgramId { get; set; } = 1;
    public bool RetailIncludePrePaymentPolicy { get; set; } = true;
    public long RetailPrePaymentPolicyId { get; set; } = 47;
    public long RetailPrePaymentConditionId { get; set; } = 45;
    public long RetailPrePaymentConditionRowId { get; set; } = 47;
    public decimal RetailPrePaymentPercent { get; set; } = 50m;
    public long RetailEPaymentBankId { get; set; } = 3;
    public long RetailEPaymentBankAccountId { get; set; } = 3;
    public int RetailEReceiptType { get; set; } = 2;
}
