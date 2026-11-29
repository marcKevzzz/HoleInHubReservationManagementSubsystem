using HoleInHub.Business.Accounts;

namespace HoleInHub.Web.Accounts;

public sealed class AccountUser
{
    public string WelcomeTitle
    {
        get
        {
            var name = (FirstName + " " + LastName).Trim();
            return name.Length > 0 ? $"Welcome back, {name}" : "Welcome back";
        }
    }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Phone { get; set; } = "";
    public int? Age { get; set; }
    public DateOnly? Birthdate { get; set; }
    public string? Address { get; set; }
    public string? GoogleSubject { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Email { get; set; } = "";
    public string NormalizedEmail { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
    public string Version { get; set; } = Guid.NewGuid().ToString("N");
    public bool EmailConfirmed { get; set; }
    public int AccessFailedCount { get; set; }
    public DateTimeOffset? LockoutEnd { get; set; }
    public string[] Roles { get; set; } = ["Customer"];
    public AccountDetails ToDetails() => new(Id, Email, NormalizedEmail, PasswordHash, SecurityStamp, Version, EmailConfirmed, AccessFailedCount, LockoutEnd?.UtcDateTime, Roles) { FirstName = FirstName, LastName = LastName, Phone = Phone, GoogleSubject = GoogleSubject, Age = Age, Birthdate = Birthdate, Address = Address };
    public static AccountUser? From(AccountDetails? a) => a is null ? null : new() { Id = a.Id, Email = a.Email, NormalizedEmail = a.NormalizedEmail, PasswordHash = a.PasswordHash, SecurityStamp = a.SecurityStamp, Version = a.Version, EmailConfirmed = a.EmailConfirmed, AccessFailedCount = a.AccessFailedCount, LockoutEnd = a.LockoutEndUtc is { } d ? new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)) : null, Roles = a.Roles, FirstName = a.FirstName, LastName = a.LastName, Phone = a.Phone, GoogleSubject = a.GoogleSubject, Age = a.Age, Birthdate = a.Birthdate, Address = a.Address };
}
