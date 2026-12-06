using System.ComponentModel.DataAnnotations;
using HoleInHub.Business.Accounts;

namespace HoleInHub.Web.ViewModels;

public class AccountContactModel
{
    [Required, StringLength(100), RegularExpression(ContactRules.NamePattern, ErrorMessage = ContactRules.NameError), Display(Name = "First name")] public string FirstName { get; set; } = "";
    [Required, StringLength(100), RegularExpression(ContactRules.NamePattern, ErrorMessage = ContactRules.NameError), Display(Name = "Last name")] public string LastName { get; set; } = "";
    [Required, StringLength(16), RegularExpression(ContactRules.PhonePattern, ErrorMessage = ContactRules.PhoneError), Display(Name = "Contact number")] public string Phone { get; set; } = "";
}
public class CustomerAccountContactModel : AccountContactModel, IValidatableObject
{
    public const string PolicyConsentError = "Agree to the Terms and Conditions and Privacy Policy to create an account.";

    [Range(typeof(bool), "true", "true", ErrorMessage = PolicyConsentError)]
    public bool PoliciesAccepted { get; set; }

    [Required(ErrorMessage = "Enter your birthdate."), DataType(DataType.Date)]
    public DateOnly? Birthdate { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (!ContactRules.IsName(FirstName))
        { yield return new ValidationResult(ContactRules.NameError, [nameof(FirstName)]); }
        if (!ContactRules.IsName(LastName))
        { yield return new ValidationResult(ContactRules.NameError, [nameof(LastName)]); }
        var clock = (TimeProvider?)context.GetService(typeof(TimeProvider)) ?? TimeProvider.System;
        if (Birthdate.HasValue && ContactRules.BirthdateError(Birthdate, clock) is string error)
        { yield return new ValidationResult(error, [nameof(Birthdate)]); }
    }
}

public sealed class AccountProfileModel : AccountContactModel, IValidatableObject
{
    public DateOnly? Birthdate { get; set; }
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Birthdate > Today)
        {
            yield return new ValidationResult("Choose today or an earlier birthdate.", [nameof(Birthdate)]);
        }
    }
    [StringLength(300, MinimumLength = 3), RegularExpression(ContactRules.AddressPattern, ErrorMessage = "Enter an address from 3 to 300 characters without control characters.")]
    public string? Address { get; set; }
    public string? PhoneCountry { get; set; }
}
public sealed class SignUpModel : CustomerAccountContactModel
{
    [StringLength(2048)] public string? ReturnUrl { get; set; }
    [Required, EmailAddress, StringLength(254)] public string Email { get; set; } = "";
    [Required, StringLength(128, MinimumLength = 8, ErrorMessage = "Use 8–128 characters."), DataType(DataType.Password)] public string Password { get; set; } = "";
    [Required, Compare(nameof(Password)), DataType(DataType.Password), Display(Name = "Confirm password")] public string ConfirmPassword { get; set; } = "";
}
public sealed class GoogleSignUpModel : CustomerAccountContactModel
{
    [StringLength(2048)] public string? ReturnUrl { get; set; }
    public string Email { get; set; } = "";
}
public sealed class SignInModel
{
    public bool RememberMe { get; set; }
    [Required, EmailAddress, StringLength(254)] public string Email { get; set; } = "";
    [Required, StringLength(128), DataType(DataType.Password)] public string Password { get; set; } = "";
    [StringLength(2048)] public string? ReturnUrl { get; set; }
}
public sealed class EmailModel
{
    [StringLength(2048)] public string? ReturnUrl { get; set; }
    [Required, EmailAddress, StringLength(254)] public string Email { get; set; } = "";
}
public sealed class ResetPasswordModel
{
    [StringLength(2048)] public string? ReturnUrl { get; set; }
    [Required, StringLength(64)] public string UserId { get; set; } = "";
    [Required, StringLength(4096)] public string Token { get; set; } = "";
    [Required, StringLength(128, MinimumLength = 8, ErrorMessage = "Use 8–128 characters."), DataType(DataType.Password)] public string Password { get; set; } = "";
    [Required, Compare(nameof(Password)), DataType(DataType.Password), Display(Name = "Confirm password")] public string ConfirmPassword { get; set; } = "";
}
