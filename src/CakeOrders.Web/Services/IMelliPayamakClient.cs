namespace CakeOrders.Web.Services;

public sealed record MelliPayamakSendResult(
    bool Succeeded,
    string? MessageId,
    string RawResponse);

public interface IMelliPayamakClient
{
    Task<MelliPayamakSendResult> SendAsync(
        string username,
        string password,
        string from,
        string to,
        string text,
        CancellationToken cancellationToken = default);
}
