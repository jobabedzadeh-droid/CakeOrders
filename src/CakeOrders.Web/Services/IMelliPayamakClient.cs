namespace CakeOrders.Web.Services;

public sealed record MelliPayamakSendResult(
    bool Succeeded,
    string? MessageId,
    string RawResponse)
{
    public string? ErrorHint { get; init; }
}

public sealed record MelliPayamakPattern(int BodyId, IReadOnlyList<string> Values);

public interface IMelliPayamakClient
{
    Task<MelliPayamakSendResult> SendAsync(
        string username,
        string password,
        string from,
        string to,
        string text,
        CancellationToken cancellationToken = default);
    Task<MelliPayamakSendResult> SendPatternAsync(
        string username,
        string password,
        string to,
        MelliPayamakPattern pattern,
        CancellationToken cancellationToken = default);
}
