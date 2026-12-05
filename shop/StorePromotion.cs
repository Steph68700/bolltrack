using Stripe;

namespace BollTrack;

public sealed record StoreOffer(string Id, string Code, int PercentOff, DateTime? ExpiresAt);

public sealed class StorePromotion(PromotionCodeService? codes = null)
{
    private readonly SemaphoreSlim refresh = new(1, 1);
    private StoreOffer? cached;
    private DateTime refreshAt;

    public async Task<StoreOffer?> Current(CancellationToken ct)
    {
        if (codes is null) return null;
        await refresh.WaitAsync(ct);
        try
        {
            var now = DateTime.UtcNow;
            if (now < refreshAt) return cached;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var results = await codes.ListAsync(new PromotionCodeListOptions {
                Code = "BOLL30", Active = true, Limit = 2, Expand = ["data.promotion.coupon"]
            }, cancellationToken: timeout.Token);
            var code = results.Data.FirstOrDefault(p => p.CustomerId is null && p.CustomerAccount is null
                && p.Restrictions?.FirstTimeTransaction != true && p.Restrictions?.MinimumAmount is null
                && p.Promotion?.Coupon is { Valid: true, PercentOff: 30 } coupon
                && coupon.AppliesTo?.Products is not { Count: > 0 });
            cached = code is null ? null : new StoreOffer(code.Id, code.Code, 30, code.ExpiresAt);
            refreshAt = now.AddSeconds(30);
            if (cached?.ExpiresAt is DateTime end && end < refreshAt) refreshAt = end;
            if (refreshAt <= now) cached = null;
            return cached;
        }
        catch (Exception ex) when (ex is StripeException or HttpRequestException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Le catalogue reste consultable. Un panier remisé doit être revalidé avant paiement.
            cached = null;
            refreshAt = DateTime.UtcNow.AddSeconds(5);
            return null;
        }
        finally { refresh.Release(); }
    }
}
