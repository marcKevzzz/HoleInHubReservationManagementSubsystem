using HoleInHub.Data.Accounts;

namespace HoleInHub.Business.Accounts;

public sealed class OrderingSignIn(OrderingCodeRedemptions redemptions)
{
    public Task<bool> RedeemAsync(string id, DateTime expiresUtc, CancellationToken ct) =>
        redemptions.TryRedeemAsync(id, expiresUtc, ct);
}
