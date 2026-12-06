using System.ComponentModel.DataAnnotations;
using HoleInHub.Business.Reservations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace HoleInHubReservationManagementSubsystem.ViewModels;

public sealed class ScheduleChangeForm
{
    [Required, Range(0, long.MaxValue)] public long? ExpectedRevision { get; set; }
    [Required] public string CommandId { get; set; } = "";
    [Required] public DateOnly? Date { get; set; }
    [Required] public TimeOnly? StartTime { get; set; }
    [Range(30, 840)] public int DurationMinutes { get; set; }
    [StringLength(500)] public string? Reason { get; set; }
    public string[] ResourceIds { get; set; } = [];
    public bool ChooseBays { get; set; }
    public string? Service { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public DateOnly? ContactBirthdate { get; set; }
    public string? ContactAddress { get; set; }
    public int Attendees { get; set; }
    public int? NonPlayerGuests { get; set; }
    public string? Notes { get; set; }
    public string? QuoteKey { get; set; }
    public string? EmailCode { get; set; }
    [BindNever, ValidateNever] public ReservationDto Booking { get; set; } = null!;
    [BindNever, ValidateNever] public IReadOnlyList<ResourceDto> Bays { get; set; } = [];
}
