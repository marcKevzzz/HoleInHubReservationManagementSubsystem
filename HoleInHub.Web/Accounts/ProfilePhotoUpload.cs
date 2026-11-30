using HoleInHub.Business.Accounts;

namespace HoleInHub.Web.Accounts;

internal static class ProfilePhotoUpload
{
    public const int RequestBytes = AccountService.MaxProfilePhotoBytes + 64 * 1024;

    public static async Task SaveAsync(AccountService accounts, string accountId, IFormFile? photo, CancellationToken ct)
    {
        if (photo is null || photo.Length is <= 0 or > AccountService.MaxProfilePhotoBytes)
        { throw new ArgumentException("Choose an image up to 4 MB."); }
        using var stream = new MemoryStream((int)photo.Length);
        await photo.CopyToAsync(stream, ct);
        await accounts.SaveProfilePhotoAsync(accountId, stream.ToArray(), ct);
    }
}
