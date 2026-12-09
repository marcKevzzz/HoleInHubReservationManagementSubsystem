using HoleInHub.Business.Accounts;

namespace HoleInHub.Business.Reservations;

public sealed record StaffCustomer(string BookingId, string FirstName, string LastName, string Email, string Phone,
    string Kind, string Reference, DateTime CreatedUtc, string? CustomerId = null, string? AccountId = null, DateOnly? Birthdate = null, string? Address = null);
public sealed record StaffCustomerDirectory(IReadOnlyList<StaffCustomer> Items, string Search, int Page, bool HasMore);
public sealed record StaffCustomerProfile(StaffCustomer Customer, IReadOnlyList<ReservationDto> Bookings, long Total,
    long Upcoming, long Completed, long Cancelled, bool UpcomingOnly, int Page, bool HasMore, DateOnly? BookingContactBirthdate = null);

public sealed partial class ReservationService
{
    public async Task<IReadOnlyDictionary<string, string>> GetCustomerAccountLinksAsync(string[] reservationIds, CancellationToken ct)
    {
        var rows = await persistence.ReadCustomerAccountLinksAsync(reservationIds, ct);
        return rows.Select(row => (row.Id, Account: LinkedAccount(row))).Where(row => row.Account is not null)
            .ToDictionary(row => row.Id, row => row.Account!);
    }

    public async Task<StaffCustomerDirectory> SearchCustomersAsync(string? search, int page, CancellationToken ct, bool newestFirst = false)
    {
        var term = search?.Trim() ?? "";
        if (term.Length is 1 or > 100)
        {
            throw new ReservationValidationException("Enter at least 2 characters and no more than 100, or clear the search to see recent contacts.");
        }
        page = Math.Clamp(page, 1, 1000);
        var digits = ContactRules.PhoneDigits(term);
        string[] phones = [];
        if (digits.Length is >= 7 and <= 15)
        {
            phones = digits.Length == 12 && digits.StartsWith("63", StringComparison.Ordinal) ? [digits, "0" + digits[2..]]
                : digits.Length == 11 && digits.StartsWith('0') ? [digits, "63" + digits[1..]] : [digits];
        }
        var result = await persistence.SearchCustomersAsync(term, phones, page, ct, newestFirst);
        return new(result.Items.Select(Contact).ToArray(), term, page, result.HasMore);
    }

    public async Task<StaffCustomerProfile?> GetCustomerProfileAsync(string bookingId, bool upcomingOnly, int page, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(bookingId) || bookingId.Length > 100) { return null; }
        page = Math.Clamp(page, 1, 1000);
        var result = await persistence.ReadCustomerProfileAsync(bookingId, upcomingOnly, page, (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime, ct);
        return result is null ? null : new(Contact(result.Customer), result.Bookings.Select(Map).ToArray(),
            result.Total, result.Upcoming, result.Completed, result.Cancelled, upcomingOnly, page, result.HasMore, result.Customer.Contact.ContactBirthdate);
    }

    private static StaffCustomer Contact(HoleInHub.Data.Reservations.CustomerContactRecord row)
    {
        var record = row.Contact;
        return new(record.Id, record.FirstName, record.LastName, record.Email, record.Phone, row.Kind, record.Reference, record.CreatedUtc, row.CustomerId, LinkedAccount(record), record.ContactBirthdate, record.ContactAddress);
    }

    private static string? LinkedAccount(HoleInHub.Data.Reservations.ReservationRecord record)
    {
        var account = string.IsNullOrWhiteSpace(record.CustomerAccountId) ? record.AccountId : record.CustomerAccountId;
        return string.IsNullOrWhiteSpace(account) || account.StartsWith("guest:", StringComparison.Ordinal) || account.StartsWith("staff:", StringComparison.Ordinal) ? null : account;
    }
}
