using MongoDB.Bson.Serialization.Attributes;

namespace HoleInHub.Data.Accounts;

public sealed class AccountRecord
{
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Phone { get; set; } = "";
    [BsonIgnoreIfNull] public int? Age { get; set; }
    [BsonIgnoreIfNull] public DateOnly? Birthdate { get; set; }
    [BsonIgnoreIfNull] public string? Address { get; set; }
    [BsonIgnoreIfNull] public string? GoogleSubject { get; set; }
    [BsonId] public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [BsonElement("account_id")] public string AccountId => BusinessIdentifier.Format("ACC", Id);
    public string Email { get; set; } = "";
    public string NormalizedEmail { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
    public string Version { get; set; } = Guid.NewGuid().ToString("N");
    public bool EmailConfirmed { get; set; }
    [BsonIgnoreIfNull] public DateTime? NotificationsReadThroughUtc { get; set; }
    public int AccessFailedCount { get; set; }
    public DateTime? LockoutEndUtc { get; set; }
    public string[] Roles { get; set; } = ["Customer"];
}
