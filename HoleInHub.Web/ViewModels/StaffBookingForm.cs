using System.ComponentModel.DataAnnotations;
using HoleInHub.Business.Reservations;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace HoleInHubReservationManagementSubsystem.ViewModels;

public sealed class StaffBookingForm
{
    [StringLength(100)] public string? CustomerProfileId { get; set; }
    public bool ExistingCustomer { get; set; }
    [BindNever] public string? SelectedCustomerName { get; set; }
    public string? ResourceId { get; set; }
    [MaxLength(8)] public string[] ResourceIds { get; set; } = [];
    [Required] public DateOnly? Date { get; set; }
    [Required] public TimeOnly? StartTime { get; set; }
    [Range(30, 840)] public int DurationMinutes { get; set; } = 30;
    [Required, StringLength(100)] public string FirstName { get; set; } = "";
    [Required, StringLength(100)] public string LastName { get; set; } = "";
    [Required, StringLength(16), RegularExpression(HoleInHub.Business.Accounts.ContactRules.PhonePattern, ErrorMessage = HoleInHub.Business.Accounts.ContactRules.PhoneError)] public string Phone { get; set; } = "";
    [Required, StringLength(300)] public string Address { get; set; } = "";
    [Required] public DateOnly? Birthdate { get; set; }
    [Range(1, 80)] public int Attendees { get; set; } = 1;
    [Range(0, 79)] public int? NonPlayerGuests { get; set; }
    public string[] MergedBayIds { get; set; } = [];
    [Required] public string Source { get; set; } = "Walk-in";
    [Required, StringLength(100)] public string IdempotencyKey { get; set; } = "";
    [BindNever] public IReadOnlyList<ResourceDto> Bays { get; set; } = [];
    [BindNever] public DateOnly Today { get; set; }
}
