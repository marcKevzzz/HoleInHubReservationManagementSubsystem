using MongoDB.Driver;

namespace HoleInHub.Data.Reservations;

public sealed record AccountReservationPage(string Filter, int Page, int PageCount,
    IReadOnlyDictionary<string, long> Counts, IReadOnlyList<ReservationRecord> Items)
{
    public const int PageSize = 20;

    public static string NormalizeFilter(string? filter) => filter is "upcoming" or "past" or "pending" or "completed" or "cancelled" or "expired" ? filter : "all";

    public static (int Page, int PageCount) Bounds(int page, long count)
    {
        var pages = (int)Math.Min(int.MaxValue / PageSize, 1 + (Math.Max(1, count) - 1) / PageSize);
        return (Math.Clamp(page, 1, pages), pages);
    }
}

public sealed partial class ReservationPersistence
{
    public async Task<AccountReservationPage> OwnedHistoryAsync(string accountId, string? view, int requestedPage,
        DateTime now, CancellationToken ct)
    {
        var filter = Builders<ReservationRecord>.Filter;
        var owner = filter.Eq(row => row.AccountId, accountId);
        var upcoming = filter.Gt(row => row.EndUtc, now) & filter.In(row => row.Status, ["Pending", "Confirmed", "Checked-In"]);
        var groups = await Reservations.Aggregate().Match(owner)
            .Group(row => new { row.Status, Future = row.EndUtc > now }, group => new { group.Key.Status, group.Key.Future, Count = group.Sum(_ => 1L) })
            .ToListAsync(ct);
        var counts = groups.Where(group => group.Status is "Pending" or "Completed" or "Cancelled" or "Expired")
            .GroupBy(group => group.Status.ToLowerInvariant())
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Count));
        counts["all"] = groups.Sum(group => group.Count);
        counts["upcoming"] = groups.Where(group => group.Future && group.Status is "Pending" or "Confirmed" or "Checked-In").Sum(group => group.Count);
        counts["past"] = counts["all"] - counts["upcoming"];

        var viewKey = AccountReservationPage.NormalizeFilter(view);
        var (page, pages) = AccountReservationPage.Bounds(requestedPage, counts.GetValueOrDefault(viewKey));
        var offset = (page - 1) * AccountReservationPage.PageSize;
        var matches = viewKey switch
        {
            "upcoming" => upcoming,
            "past" => !upcoming,
            "all" => filter.Empty,
            _ => filter.Eq(row => row.Status, char.ToUpperInvariant(viewKey[0]) + viewKey[1..])
        };
        var sort = Builders<ReservationRecord>.Sort;
        var ascending = sort.Ascending(row => row.StartUtc).Ascending(row => row.Id);
        var descending = sort.Descending(row => row.StartUtc).Descending(row => row.Id);
        Task<List<ReservationRecord>> ReadRows(FilterDefinition<ReservationRecord> criteria, SortDefinition<ReservationRecord> order,
            int skip, int take) => Reservations.Find(owner & criteria).Sort(order).Skip(skip).Limit(take)
                .Project(row => new ReservationRecord
                {
                    Id = row.Id,
                    Reference = row.Reference,
                    Service = row.Service,
                    Status = row.Status,
                    StartUtc = row.StartUtc,
                    EndUtc = row.EndUtc,
                    ReviewDeadlineUtc = row.ReviewDeadlineUtc,
                    ResourceIds = row.ResourceIds,
                    ResourceNames = row.ResourceNames,
                    Attendees = row.Attendees
                }).ToListAsync(ct);

        List<ReservationRecord> items;
        if (viewKey == "pending")
        {
            // Pending requests have always put upcoming sessions first and past requests last.
            var upcomingCount = groups.Where(group => group.Status == "Pending" && group.Future).Sum(group => group.Count);
            var upcomingTake = (int)Math.Clamp(upcomingCount - offset, 0, AccountReservationPage.PageSize);
            items = upcomingTake > 0 ? await ReadRows(matches & upcoming, ascending, offset, upcomingTake) : [];
            if (upcomingTake < AccountReservationPage.PageSize)
            {
                items.AddRange(await ReadRows(matches & !upcoming, descending, (int)Math.Max(0, offset - upcomingCount),
                    AccountReservationPage.PageSize - upcomingTake));
            }
        }
        else
        {
            items = await ReadRows(matches, viewKey == "upcoming" ? ascending : descending, offset, AccountReservationPage.PageSize);
        }
        return new(viewKey, page, pages, counts, items);
    }

    public Task<List<ReservationRecord>> OwnedTransactionsAsync(string accountId, CancellationToken ct) =>
        Reservations.Find(row => row.AccountId == accountId && (row.Service == "WholeShop" || row.DepositDeadlineUtc != null || row.PosDeposit != null) && row.PaymentStatus != "NotRequired")
            .SortByDescending(row => row.CreatedUtc).Project(row => new ReservationRecord
            {
                Id = row.Id,
                Reference = row.Reference,
                CreatedUtc = row.CreatedUtc,
                Status = row.Status,
                Service = row.Service,
                PaymentStatus = row.PaymentStatus,
                PaymentReference = row.PaymentReference,
                RentalTotal = row.RentalTotal,
                DepositAmount = row.DepositAmount,
                PosDeposit = row.PosDeposit,
                PosDepositRefund = row.PosDepositRefund,
                History = row.History.Where(entry => entry.EventType == "ReservationCancelled"
                    || (entry.EventType == "DemoPaymentRecorded" && (entry.Actor == "Local checkout" || entry.Actor == "Demo POS"))).ToList()
            }).ToListAsync(ct);
}
