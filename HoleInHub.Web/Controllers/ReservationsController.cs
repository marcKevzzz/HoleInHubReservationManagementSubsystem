using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using HoleInHub.Business.Accounts;
using HoleInHub.Business.Reservations;
using HoleInHub.Business.Services;
using HoleInHub.Web.Accounts;
using HoleInHubReservationManagementSubsystem.Localization;
using HoleInHubReservationManagementSubsystem.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
namespace HoleInHubReservationManagementSubsystem.Controllers;

public sealed class ReservationsController(ReservationService reservations, GuestBookingService guests,
    IDataProtectionProvider protection, IOptions<ReservationPolicy> policy,
    IOptions<AccountEmailOptions> emailOptions, IHostEnvironment environment, TimeProvider clock, AccountService accounts, GuestReservationSession guestAccess,
    IServiceCatalog catalog) : Controller
{
    [AllowAnonymous] public IActionResult Availability() => NotFound();
    [AllowAnonymous, HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CheckAvailability(DateOnly date, TimeOnly startTime, int durationMinutes, string? service, CancellationToken ct,
        string? rescheduleId = null, string? token = null)
    {
        var booking = rescheduleId is null ? null : await AccessibleAsync(rescheduleId, token, ct);
        if (rescheduleId is not null && (booking is null || booking.ClassSessionId is not null
            || !ReservationService.CanRequestScheduleChange(booking, clock.GetUtcNow().UtcDateTime))) { return NotFound(); }
        if (!ModelState.IsValid || date == DateOnly.MinValue)
        { return BadRequest(new { message = CustomerText.T("Choose a valid date and time.") }); }
        var (type, entryId) = BookingChoice(service);
        try
        {
            return booking is null
                ? Json(await reservations.GetAvailabilityAsync(date, startTime, durationMinutes, type, ct, entryId, enforceStaffReview: true))
                : Json(await reservations.GetScheduleChangeAvailabilityAsync(booking, date, startTime, durationMinutes, ct));
        }
        catch (ReservationValidationException error) { return BadRequest(new { message = CustomerText.Error(error.Message) }); }
    }

    [AllowAnonymous, HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> BayDay(DateOnly date, string service, CancellationToken ct)
    {
        var (type, entryId) = BookingChoice(service);
        if (!ModelState.IsValid || date == DateOnly.MinValue || date == DateOnly.MaxValue || type is not ("VIP" or "Regular"))
        { return BadRequest(); }
        try { return Json(await reservations.GetBayDayAsync(date, type, ct, entryId)); }
        catch (ReservationValidationException error) { return BadRequest(new { message = CustomerText.Error(error.Message) }); }
    }

    private static (string Type, string? EntryId) BookingChoice(string? value)
    {
        var parts = (value ?? "").Split(':', 2);
        return (parts[0], parts.Length == 2 ? parts[1] : null);
    }
    [AllowAnonymous, HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ReviewWindows(CancellationToken ct) => Json(await reservations.GetBookingReviewWindowsAsync(ct));

    [AllowAnonymous, HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> WholeShopCalendar(int year, int month, string? service, CancellationToken ct)
    {
        if (!ModelState.IsValid) { return BadRequest(); }
        var (type, entryId) = BookingChoice(service ?? "WholeShop");
        if (type != "WholeShop") { return BadRequest(); }
        try { return Json(await reservations.GetWholeShopCalendarAsync(year, month, entryId, ct)); }
        catch (ReservationValidationException error) { return BadRequest(new { message = CustomerText.Error(error.Message) }); }
    }
    [AllowAnonymous, HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> RentalQuote(DateOnly date, TimeOnly startTime, int durationMinutes, CancellationToken ct,
        string service = "WholeShop", int bayCount = 1)
    {
        if (!ModelState.IsValid || date == DateOnly.MinValue)
        { return BadRequest(new { message = CustomerText.T("Choose a valid date and time.") }); }
        var (type, entryId) = BookingChoice(service);
        try
        {
            var quote = await reservations.GetQuoteAsync(date, startTime, durationMinutes, type, entryId, bayCount, DemoAllowed, ct);
            return Json(new
            {
                rentalTotal = quote.Total,
                quote.DepositAmount,
                quote.Currency,
                quote.Lines,
                quoteKey = ReservationService.QuoteKey(quote, type, entryId, date, startTime, durationMinutes, bayCount)
            });
        }
        catch (ReservationValidationException error) { return BadRequest(new { message = CustomerText.Error(error.Message) }); }
    }
    [Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(string? view, CancellationToken ct, int page = 1)
    {
        return View(await reservations.GetOwnedHistoryAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, view, page, ct));
    }
    [Authorize] public async Task<IActionResult> Details(string id, CancellationToken ct) { Response.Headers.CacheControl = "no-store"; ViewData["DemoPayments"] = DemoAllowed; var booking = await reservations.GetOwnedAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, id ?? "", ct); return booking is null ? NotFound() : View(booking); }
    [AllowAnonymous]
    public async Task<IActionResult> Create(DateOnly? date, TimeOnly? startTime, int? durationMinutes, string? service, string? resourceId, bool editDraft, bool recover, CancellationToken ct,
        string? rescheduleId = null, string? token = null)
    {
        if (rescheduleId is not null)
        {
            var booking = await AccessibleAsync(rescheduleId, token, ct);
            if (booking is null) { return MissingAccess(rescheduleId, token); }
            if (!await CanOpenScheduleChangeAsync(booking, ct)) { return BadRequest("This booking is not eligible for a schedule change."); }
            var start = StaffReviewQueue.Local(booking.StartUtc);
            return await ScheduleChangeViewAsync(booking, token, new ScheduleChangeForm
            {
                ExpectedRevision = booking.Revision,
                CommandId = Guid.NewGuid().ToString("N"),
                Date = DateOnly.FromDateTime(start),
                StartTime = TimeOnly.FromDateTime(start),
                DurationMinutes = (int)(booking.EndUtc - booking.StartUtc).TotalMinutes,
                ResourceIds = booking.ResourceIds
            }, ct);
        }
        var resources = await reservations.GetCatalogAsync(ct);
        var (type, entryId) = BookingChoice(service);
        var model = new SubmitReservationRequest
        {
            ClassSessionId = type == "KpgaGroup" ? Request.Query["classSessionId"].FirstOrDefault() : null,
            Date = date ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, ReservationRules.Manila).DateTime.AddDays(1)),
            StartTime = startTime ?? new TimeOnly(11, 0),
            DurationMinutes = durationMinutes ?? 60,
            Service = string.IsNullOrEmpty(type) ? "Regular" : type,
            ServiceEntryId = entryId,
            IdempotencyKey = Guid.NewGuid().ToString("N")
        };
        if (model.Service == "WholeShop" && startTime == null && durationMinutes == null)
        {
            model.StartTime = new TimeOnly(15, 0); model.DurationMinutes = 360;
        }
        if (model.Service == "KpgaGroup" && startTime == null) { model.StartTime = new TimeOnly(15, 0); }
        if (editDraft && User.Identity?.IsAuthenticated != true)
        {
            var draft = await guests.DraftAsync(GuestSession(), ct);
            if (draft != null)
            {
                try { model = JsonSerializer.Deserialize<SubmitReservationRequest>(protection.CreateProtector("BookingDraft").Unprotect(draft.ProtectedDraft)) ?? model; }
                catch (Exception error) when (error is CryptographicException or JsonException) { ModelState.AddModelError("", "Your saved request expired. Enter your booking details again."); }
            }
        }
        var recovered = false;
        if (recover && TempData.Peek("BookingRecovery") is string saved)
        {
            try
            {
                var recovery = JsonSerializer.Deserialize<BookingRecoveryState>(saved);
                if (recovery != null && recovery.SavedUtc <= clock.GetUtcNow() && clock.GetUtcNow() - recovery.SavedUtc <= TimeSpan.FromMinutes(30))
                {
                    model = recovery.Request;
                    recovered = true;
                    ViewData["RecoveryMessage"] = "Your booking details were restored. Review availability and retry submission.";
                }
            }
            catch (JsonException) { ModelState.AddModelError("", "Your saved request expired. Enter your booking details again."); }
        }
        if (date.HasValue && startTime.HasValue || editDraft || recover)
        {
            try { await reservations.PreviewBookingIntervalAsync(model.Date, model.StartTime, model.DurationMinutes, model.Service, ct, model.ServiceEntryId); }
            catch (ReservationValidationException error) { ModelState.AddModelError(error.Field ?? "", error.Message); }
        }
        if (resourceId is not null && resources.Any(resource => resource.Id == resourceId && resource.Service == model.Service))
        {
            model.ResourceIds = [resourceId];
        }
        if (User.Identity?.IsAuthenticated == true)
        {
            if (!recovered)
            {
                var account = await accounts.FindByIdAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct);
                var contact = account is not null && !string.IsNullOrWhiteSpace(account.FirstName) && !string.IsNullOrWhiteSpace(account.LastName) && !string.IsNullOrWhiteSpace(account.Phone)
                    ? null : await reservations.GetLatestContactAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct);
                model.ContactBirthdate = account?.Birthdate;
                model.FirstName = !string.IsNullOrWhiteSpace(account?.FirstName) ? account.FirstName : contact?.FirstName ?? "";
                model.LastName = !string.IsNullOrWhiteSpace(account?.LastName) ? account.LastName : contact?.LastName ?? "";
                model.Phone = ContactRules.PhoneDigits(!string.IsNullOrWhiteSpace(account?.Phone) ? account.Phone : contact?.Phone);
            }
            model.Email = User.FindFirstValue(ClaimTypes.Email);
        }
        await PrepareAsync(model, ct, resources);
        ViewData["RequestedExperience"] = !string.IsNullOrEmpty(service) || editDraft || recovered;
        if (recover) { TempData.Remove("BookingRecovery"); }
        return View(model);
    }
    private bool DemoAllowed => (environment.IsDevelopment() || environment.IsEnvironment("Demo")) && policy.Value.DemoPaymentsEnabled;
    private string GuestSession()
    {
        var value = Request.Cookies["hih-booking"];
        if (value is { Length: 64 } && value.All(Uri.IsHexDigit))
        {
            return value;
        }

        value = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Response.Cookies.Append("hih-booking", value, new CookieOptions { HttpOnly = true, Secure = !environment.IsDevelopment() || Request.IsHttps, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromHours(8), IsEssential = true });
        return value;
    }
    private async Task PrepareAsync(SubmitReservationRequest request, CancellationToken ct, IReadOnlyList<ResourceDto>? resources = null)
    {
        ViewData["SharedClassesEnabled"] = reservations.SharedClassesEnabled;
        if (reservations.SharedClassesEnabled && request.Service == "KpgaGroup")
        {
            ViewData["ClassSessions"] = await reservations.FamilyClassesAsync(request.ServiceEntryId, 1, ct);
        }
        ViewData["Resources"] = resources ?? await reservations.GetCatalogAsync(ct);
        var services = await catalog.GetActiveAsync(ct);
        ViewData["BookingServices"] = services;
        if (reservations.SharedClassesEnabled)
        {
            var programs = new Dictionary<string, FamilyClassOption[]>();
            foreach (var offering in services.Where(x => x.BookingService == "KpgaGroup"))
            {
                programs[offering.Id] = (await reservations.FamilyClassesAsync(offering.Id, 1, ct, showClosedPrograms: true)).ToArray();
            }
            ViewData["Programs"] = programs;
        }
        GuestSession();
        ViewData["ReviewWindows"] = await reservations.GetBookingReviewWindowsAsync(ct);
        ViewData["DemoPayments"] = DemoAllowed;
        Response.Headers.CacheControl = "no-store";
    }
    [HttpPost, AllowAnonymous, ValidateAntiForgeryToken, EnableRateLimiting("accounts")]
    public async Task<IActionResult> Create(SubmitReservationRequest request, CancellationToken ct)
    {
        ViewData["RequestedExperience"] = true;
        var (type, entryId) = BookingChoice(request.Service);
        request.Service = type;
        request.ServiceEntryId = entryId;
        if (reservations.SharedClassesEnabled && type == "KpgaGroup")
        {
            var form = await Request.ReadFormAsync(ct);
            if (!int.TryParse(form["learnerCount"], out var count) || count is < 1 or > 8)
            {
                return BadRequest();
            }

            ViewData["LearnerCount"] = count;
            if (form["intent"] == "familyForm" || form["ReviewedClassSessionId"] != request.ClassSessionId
                || form["ReviewedLearnerCount"] != count.ToString() || request.Learners?.Length != count)
            {
                ModelState.Clear();
                await PrepareAsync(request, ct);
                return View(request);
            }
        }

        if (ContactRules.BirthdateError(request.ContactBirthdate, clock, adultRequired: true) is string birthdateError)
        { ModelState.AddModelError(nameof(request.ContactBirthdate), birthdateError); }
        if (string.IsNullOrWhiteSpace(request.ContactAddress)) { ModelState.AddModelError(nameof(request.ContactAddress), "Enter your address."); }
        if (!ContactRules.IsName(request.FirstName)) { ModelState.AddModelError(nameof(request.FirstName), ContactRules.NameError); }
        if (!ContactRules.IsName(request.LastName)) { ModelState.AddModelError(nameof(request.LastName), ContactRules.NameError); }
        if (!ContactRules.IsPhone(request.Phone)) { ModelState.AddModelError(nameof(request.Phone), ContactRules.PhoneError); }
        if (User.Identity?.IsAuthenticated == true) { request.Email = User.FindFirstValue(ClaimTypes.Email); ModelState.Remove(nameof(request.Email)); }
        if (request.Service == "WholeShop") { request.ResourceIds = (await reservations.GetRentalBaysAsync(entryId, ct)).Select(x => x.Id).ToArray(); }
        // The public form collects one total; never fabricate a player/non-player split.
        request.Participants = [];
        var session = GuestSession();
        request.Email = request.Email?.Trim().ToLowerInvariant();
        var submittedEmail = request.Email ?? "";
        if (User.Identity?.IsAuthenticated != true
            && (submittedEmail.Length == 0 || submittedEmail.Length > 254
                || !System.Net.Mail.MailAddress.TryCreate(submittedEmail, out var emailAddress)
                || emailAddress.Address != submittedEmail))
        {
            ModelState.AddModelError(nameof(request.Email), "Enter a valid email address.");
        }
        if (request.Attendees is < 1 or > 640)
        {
            ModelState.AddModelError(nameof(request.Attendees), "Enter a guest count from 1 to 640.");
        }
        if (ModelState.IsValid)
        {
            try
            {
                if (User.Identity?.IsAuthenticated == true)
                {
                    if (!User.HasClaim("email_verified", "true")) { throw new ReservationValidationException("Verify your email before submitting a reservation."); }
                    return await CompleteAsync(request, session, User.FindFirstValue(ClaimTypes.Email) ?? "", ct);
                }
                var received = await reservations.FindSubmittedAsync(request, "guest:" + GuestBookingService.Hash(session), request.Email ?? "", DemoAllowed, ct);
                if (received != null) { return RedirectToAction(nameof(Confirmation), new { id = received.Id, token = GuestBookingService.AccessToken(session, request.IdempotencyKey) }); }
                await reservations.ValidateSubmissionAsync(request, DemoAllowed, ct);
                if (await guests.VerifiedEmailAsync(session, ct) == request.Email)
                {
                    return await CompleteAsync(request, session, request.Email!, ct, true);
                }
                await SendCodeAsync(session, request, ct);
                return RedirectToAction(nameof(Verify));
            }
            catch (ReservationValidationException error) { ModelState.AddModelError("", error.Message); }
        }
        await PrepareAsync(request, ct);
        return View(request);
    }
    private async Task SendCodeAsync(string session, SubmitReservationRequest request, CancellationToken ct)
    {
        var email = request.Email ?? "";
        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var body = "protected:" + protection.CreateProtector("BookingEmail").Protect($"Your Hole In Hub booking code is {code}. It expires in 10 minutes. Do not share it.");
        var draft = protection.CreateProtector("BookingDraft").Protect(JsonSerializer.Serialize(request));
        await guests.IssueAsync(session, email, GuestBookingService.CodeHash(session, email, code), body, ct, draft);
    }
    [AllowAnonymous, HttpGet]
    public async Task<IActionResult> Verify(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var draft = await guests.DraftAsync(GuestSession(), ct);
        return View(VerificationModel(draft));
    }
    [AllowAnonymous, HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("accounts")]
    public async Task<IActionResult> Verify(string? code, string? intent, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var session = GuestSession();
        var draft = await guests.DraftAsync(session, ct);
        if (draft == null) { return View(new BookingVerificationViewModel { Expired = true }); }
        SubmitReservationRequest? request;
        try { request = JsonSerializer.Deserialize<SubmitReservationRequest>(protection.CreateProtector("BookingDraft").Unprotect(draft.ProtectedDraft)); }
        catch (Exception error) when (error is CryptographicException or JsonException) { return View(new BookingVerificationViewModel { Expired = true }); }
        if (request == null) { return View(new BookingVerificationViewModel { Expired = true }); }
        try
        {
            if (intent == "resend")
            {
                await reservations.ResolveBookingServiceAsync(request.Service, request.ServiceEntryId, ct);
                await SendCodeAsync(session, request, ct);
                ViewData["VerificationMessage"] = "A new code has been queued. Check your inbox shortly.";
                draft = await guests.DraftAsync(session, ct) ?? draft;
            }
            else
            {
                if (!draft.Verified) { await guests.VerifyAsync(session, draft.Email, code ?? "", ct); }
                return await CompleteAsync(request, session, draft.Email, ct, true);
            }
        }
        catch (ReservationValidationException error) { ModelState.AddModelError("", error.Message); }
        return View(VerificationModel(await guests.DraftAsync(session, ct)));
    }
    private BookingVerificationViewModel VerificationModel(GuestBookingDraftDto? draft) => new()
    {
        Email = draft?.Email ?? "",
        Expired = draft == null,
        Verified = draft?.Verified == true,
        ExpiresUtc = draft?.ExpiresUtc,
        ResendAfterUtc = draft?.ResendAfterUtc,
        ServerNowUtc = clock.GetUtcNow().UtcDateTime
    };
    private async Task<IActionResult> CompleteAsync(SubmitReservationRequest request, string session, string verifiedEmail, CancellationToken ct, bool forceGuest = false)
    {
        var account = User.Identity?.IsAuthenticated == true && !forceGuest;
        var access = GuestBookingService.AccessToken(session, request.IdempotencyKey);
        var owner = account ? User.FindFirstValue(ClaimTypes.NameIdentifier)! : "guest:" + GuestBookingService.Hash(session);
        var publicBase = emailOptions.Value.PublicBaseUrl;
        if (!Uri.TryCreate(publicBase, UriKind.Absolute, out var baseUri) || (baseUri.Scheme != "https" && !(environment.IsDevelopment() && baseUri.Scheme == "http")))
        {
            throw new ReservationValidationException("Booking email links are not configured. Please contact the venue.");
        }
        var statusPath = account ? "/Reservations" : $"/Reservations/Status?token={access}";
        var localStart = request.Date.ToDateTime(request.StartTime);
        var sessionDetails = $"Session: {localStart:dd MMM yyyy h:mm tt} (Asia/Manila)";
        if (request.ClassSessionId != null)
        {
            var lesson = (await reservations.FamilyClassesAsync(request.ServiceEntryId, 1, ct)).FirstOrDefault(x => x.ClassSessionId == request.ClassSessionId);
            if (lesson != null)
            {
                DateTime[] dates = lesson.Dates.Length > 0 ? lesson.Dates : [lesson.StartUtc];
                sessionDetails = "Lessons (Asia/Manila): " + string.Join(", ", dates.Select(x => DashboardMetrics.Local(x).ToString("dd MMM yyyy h:mm tt")));
            }
        }
        var receipt = "protected:" + protection.CreateProtector("BookingEmail").Protect(
            $"Hi {request.FirstName.Trim()},\n\nYour reservation request has been received.\nReservation status: Pending\nExperience: {ReservationLabels.Service(request.Service)}\n{sessionDetails}\nNumber of guests: {request.Attendees}\n\n" +
            (request.Service == "WholeShop" ? "Complete the 50% deposit before the deadline shown in your booking.\n\n" : "Your request is awaiting staff approval. Review runs during operating hours and resumes at the next opening. Your selected bays are held while Pending. Check your booking for the review deadline. This email does not confirm your reservation.\n\n") +
            $"View your reservation ID, details and updates: {publicBase.TrimEnd('/')}{statusPath}");
        var result = await reservations.SubmitAsync(request, owner, verifiedEmail, ct,
            account ? null : GuestBookingService.Hash(session), account ? null : GuestBookingService.Hash(access), DemoAllowed, receipt);
        new ToastNotice("success", CustomerText.T("Request received")).Store(TempData);
        return RedirectToAction(nameof(Confirmation), new { id = result.Id, token = account ? null : access });
    }
    [AllowAnonymous, HttpGet]
    public async Task<IActionResult> Confirmation(string id, string? token, CancellationToken ct)
    {
        var booking = await AccessibleAsync(id, token, ct);
        ViewData["AccessToken"] = token;
        ViewData["DemoPayments"] = DemoAllowed;
        ViewData["SharedClassesEnabled"] = reservations.SharedClassesEnabled;
        return booking == null ? NotFound() : View(booking);
    }
    [AllowAnonymous, HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ClassReminder(string id, string? token, bool enable, CancellationToken ct)
    {
        var booking = await AccessibleAsync(id, token, ct);
        if (booking?.ClassSessionId == null || !reservations.SharedClassesEnabled) { return NotFound(); }
        var origin = emailOptions.Value.PublicBaseUrl.TrimEnd('/');
        if (enable && (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && !(environment.IsDevelopment() && uri.Scheme == "http"))))
        { return Problem("Reminder email links are unavailable."); }
        await reservations.SetClassReminderAsync(id, enable ? origin : null, ct);
        return RedirectToAction(nameof(Confirmation), new { id, token });
    }


    private async Task<ReservationDto?> AccessibleAsync(string? id, string? token, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        if (!string.IsNullOrEmpty(token))
        {
            return token.Length == 64 ? await reservations.GetAccessAsync(id ?? "", GuestBookingService.Hash(token), ct) : null;
        }

        var owned = User.Identity?.IsAuthenticated == true ? await reservations.GetOwnedAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, id ?? "", ct) : null;
        if (owned is not null) { return owned; }
        var email = guestAccess.Email(HttpContext);
        var guestBooking = email is not null ? await reservations.GetGuestDetailAsync(email, id ?? "", ct) : null;
        if (guestBooking is not null) { ViewData["GuestAccess"] = true; }
        return guestBooking;
    }
    private IActionResult MissingAccess(string? id, string? token) => string.IsNullOrEmpty(token) && (Request.Query["guest"] == "true" || Request.Cookies.ContainsKey(GuestReservationSession.AccessCookie)) && guestAccess.Email(HttpContext) is null
        ? RedirectToAction("Find", "GuestReservations", new { returnUrl = "/guest/reservations/details/" + Uri.EscapeDataString(id ?? "") }) : NotFound();
    [AllowAnonymous, HttpGet]
    public async Task<IActionResult> Status(string? id, string? token, CancellationToken ct)
    {
        var booking = await AccessibleAsync(id, token, ct);
        ViewData["AccessToken"] = token;
        ViewData["DemoPayments"] = DemoAllowed;
        return booking == null ? MissingAccess(id, token) : View("Details", booking);
    }
    [AllowAnonymous, HttpGet]
    public async Task<IActionResult> Checkout(string? id, string? token, CancellationToken ct)
    {
        if (!DemoAllowed)
        {
            return NotFound();
        }

        var booking = await AccessibleAsync(id, token, ct);
        ViewData["AccessToken"] = token;
        return booking is null ? MissingAccess(id, token) : booking.Service != "WholeShop" ? NotFound() : View(booking);
    }
    [AllowAnonymous, HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("accounts")]
    [ActionName("Checkout")]
    public async Task<IActionResult> SubmitDeposit(string id, string? token, CancellationToken ct)
    {
        if (!DemoAllowed)
        {
            return NotFound();
        }

        var booking = await AccessibleAsync(id, token, ct);
        if (booking?.Service != "WholeShop")
        {
            return booking is null ? MissingAccess(id, token) : NotFound();
        }

        try
        {
            var outcome = policy.Value.TestDepositOutcome;
            var accepted = await reservations.DemoPaymentAsync(id, outcome, DemoAllowed, ct);
            if (accepted && outcome == "success")
            {
                return RedirectToAction(nameof(Confirmation), new { id, token });
            }

            TempData["BookingMessage"] = accepted ? "The deposit was not completed. You can retry before the deadline." : "This hold has ended. Contact the venue for assistance.";
        }
        catch (ReservationValidationException error) { TempData["BookingMessage"] = error.Message; }
        return ViewData["GuestAccess"] is true ? RedirectToAction("Details", "GuestReservations", new { id }) : RedirectToAction(nameof(Status), new { id, token });
    }
    [AllowAnonymous, HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("accounts")]
    public async Task<IActionResult> CancelLearner(string id, string learnerId, string? token, CancellationToken ct)
    {
        var booking = await AccessibleAsync(id, token, ct);
        if (booking is null)
        {
            return MissingAccess(id, token);
        }

        if (!await reservations.CancelFamilyLearnerAsync(id, learnerId, "Customer", ct))
        {
            return BadRequest("This learner seat cannot be cancelled.");
        }

        return RedirectToAction(nameof(Confirmation), new { id, token });
    }

    [AllowAnonymous, HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("accounts")]
    public async Task<IActionResult> RequestCancellation(string? id, string? token, CancellationToken ct, string? reason = null)
    {
        var booking = await AccessibleAsync(id, token, ct);
        if (booking == null)
        {
            return MissingAccess(id, token);
        }

        if (reason?.Length > 500) { return BadRequest("Use up to 500 characters for your cancellation note."); }
        var accepted = await reservations.ReviewAsync(booking.Id, "request-cancellation", "Customer", ct, reason);
        var message = !accepted
            ? "Online cancellation is available until one hour before the session for Pending or Confirmed bookings."
            : booking.Service == "WholeShop"
                ? "Cancellation requested. Your booking remains allocated until staff approves. Deposit refunds are arranged with the venue."
                : "Reservation cancelled. Any remaining bay hold has been released.";
        var title = !accepted ? "Cancellation unavailable" : booking.Service == "WholeShop" ? "Cancellation requested" : "Reservation cancelled";
        new ToastNotice(accepted ? "success" : "warning", CustomerText.T(title), CustomerText.T(message)).Store(TempData);
        return ViewData["GuestAccess"] is true ? RedirectToAction("Details", "GuestReservations", new { id }) : RedirectToAction(nameof(Status), new { id, token });
    }

    [AllowAnonymous, HttpGet]
    public async Task<IActionResult> Change(string? id, string? token, CancellationToken ct)
    {
        var booking = await AccessibleAsync(id, token, ct);
        if (booking is null) { return MissingAccess(id, token); }
        if (!await CanOpenScheduleChangeAsync(booking, ct)) { return BadRequest("This booking is not eligible for a schedule change."); }
        return RedirectToRoute("reservation", new { rescheduleId = booking.Id, token,
            guest = ViewData["GuestAccess"] is true ? "true" : null });
    }

    [AllowAnonymous, HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("accounts")]
    public async Task<IActionResult> Change(string? id, string? token, ScheduleChangeForm form, CancellationToken ct)
    {
        var booking = await AccessibleAsync(id, token, ct);
        if (booking is null) { return MissingAccess(id, token); }
        if (ModelState.IsValid)
        {
            try
            {
                await reservations.RequestScheduleChangeAsync(new(booking.Id, form.ExpectedRevision!.Value, form.CommandId,
                    form.Date!.Value, form.StartTime!.Value, form.DurationMinutes, form.Reason?.Trim() ?? "")
                {
                    ResourceIds = form.ChooseBays || form.ResourceIds.Length > 0 ? form.ResourceIds : null
                }, "Customer", ct);
                new ToastNotice("success", CustomerText.T("Change requested"), CustomerText.T("Your original booking stays reserved until staff approves.")).Store(TempData);
                return ViewData["GuestAccess"] is true ? RedirectToAction("Details", "GuestReservations", new { id })
                    : RedirectToAction(nameof(Status), new { id, token });
            }
            catch (ReservationValidationException error) { ModelState.AddModelError(error.Field ?? "", error.Message); }
        }
        return await ScheduleChangeViewAsync(booking, token, form, ct);
    }

    private async Task<bool> CanOpenScheduleChangeAsync(ReservationDto booking, CancellationToken ct) =>
        ReservationService.CanRequestScheduleChange(booking, clock.GetUtcNow().UtcDateTime) && !await reservations.IsJuniorProgramAsync(booking, ct);

    private async Task<IActionResult> ScheduleChangeViewAsync(ReservationDto booking, string? token, ScheduleChangeForm form, CancellationToken ct)
    {
        ViewData["AccessToken"] = token;
        form.Booking = booking;
        form.ChooseBays = booking.ClassSessionId is null;
        form.Bays = form.ChooseBays ? await reservations.GetScheduleChangeBaysAsync(booking, ct) : [];
        var service = (await catalog.GetActiveAsync(ct)).FirstOrDefault(item =>
            item.Id == (booking.ServiceEntryId ?? booking.Service) && item.BookingService == booking.Service);
        ViewData["BookingServices"] = new[] { service ?? new ServiceCatalogItem(booking.ServiceEntryId ?? booking.Service,
            booking.RentalTitle ?? ReservationLabels.Service(booking.Service), BookingGallery.Fallback, "", "", "", "", "")
            { BookingService = booking.Service } };
        ViewData["Resources"] = form.Bays;
        ViewData["ScheduleChangeForm"] = form;
        return View(nameof(Create), new SubmitReservationRequest
        {
            Service = booking.Service,
            ServiceEntryId = booking.ServiceEntryId,
            Date = form.Date.GetValueOrDefault(),
            StartTime = form.StartTime.GetValueOrDefault(),
            DurationMinutes = form.DurationMinutes,
            ResourceIds = form.ResourceIds,
            Attendees = booking.Attendees,
            FirstName = booking.FirstName,
            LastName = booking.LastName
        });
    }
}
