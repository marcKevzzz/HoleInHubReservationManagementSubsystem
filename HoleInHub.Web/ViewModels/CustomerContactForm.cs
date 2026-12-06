using System.ComponentModel.DataAnnotations;
using HoleInHub.Web.ViewModels;
namespace HoleInHubReservationManagementSubsystem.ViewModels;

public sealed class CustomerContactForm : AccountContactModel
{
    [Required(ErrorMessage = "Enter the customer's birthdate."), DataType(DataType.Date)] public DateOnly? Birthdate { get; set; }
    [Required(ErrorMessage = "Enter the customer's email."), EmailAddress, StringLength(254)] public string? Email { get; set; }
    [Required(ErrorMessage = "Enter the customer's address."), StringLength(300, MinimumLength = 3), RegularExpression(HoleInHub.Business.Accounts.ContactRules.AddressPattern)] public string? Address { get; set; }
    [Required, RegularExpression("^[a-f0-9]{32}$")] public string CommandId { get; set; } = Guid.NewGuid().ToString("N");
}
