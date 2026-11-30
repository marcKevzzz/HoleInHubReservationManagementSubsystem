using System.ComponentModel.DataAnnotations;
using HoleInHub.Business.Accounts;
using HoleInHub.Web.ViewModels;

namespace HoleInHubReservationManagementSubsystem.ViewModels;

public sealed class TeamMemberForm : AccountContactModel
{
    [DataType(DataType.Date)] public DateOnly? Birthdate { get; set; }
    [Required, EmailAddress, StringLength(254)] public string Email { get; set; } = "";
    [Required] public string Role { get; set; } = StaffRoles.Staff;
    [StringLength(300, MinimumLength = 3), RegularExpression(HoleInHub.Business.Accounts.ContactRules.AddressPattern)] public string? Address { get; set; }
    [Required, RegularExpression("^[a-f0-9]{32}$")] public string CommandId { get; set; } = Guid.NewGuid().ToString("N");
}
