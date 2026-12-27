namespace CakeOrders.Infrastructure.Rahkaran;

public interface IRahkaranCredentialSource
{
    (string Username, string Password)? Read();
}
