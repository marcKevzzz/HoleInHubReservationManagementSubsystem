using System.Globalization;
using HoleInHubReservationManagementSubsystem.Localization;
using Microsoft.AspNetCore.Mvc;

namespace HoleInHubReservationManagementSubsystem.ViewModels;

public static class SignInPause
{
    public const string Message = "Too many sign-in attempts. Wait for the sign-in button to become available.";

    public static void Apply(Controller controller, DateTimeOffset until, DateTimeOffset now)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
        controller.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        controller.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        controller.ViewData["SignInRetrySeconds"] = seconds;
        new ToastNotice("warning", CustomerText.T("Sign-in temporarily locked"), CustomerText.T(Message), AutoDismiss: true).Store(controller.TempData);
    }
}
