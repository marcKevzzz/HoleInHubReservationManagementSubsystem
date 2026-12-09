using System.Globalization;
using System.Security.Claims;
using HoleInHub.Business.Accounts;
using HoleInHub.Business.Customers;
using HoleInHub.Business.Reservations;
using HoleInHub.Web.Accounts;
using HoleInHubReservationManagementSubsystem.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace HoleInHubReservationManagementSubsystem.Controllers;

[Authorize(Policy = StaffAuthorization.Workspace), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class BookingReviewController(ReservationService reservations, TimeProvider clock, IOptions<AccountEmailOptions> emailOptions, CustomerProfileService customerProfiles, AccountService accounts) : Controller
{
    internal const string ScheduleListPreference = "staff-schedule-list";
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), ReservationRules.Manila).DateTime);

    private string? ScheduleListReturn()
    {
        var url = Request.Query["returnSchedule"].FirstOrDefault();
        var list = Url.Action(nameof(List));
        return list is not null && Url.IsLocalUrl(url) && (url == list || url!.StartsWith(list + "?", StringComparison.Ordinal)) ? url : null;
    }

    private static bool TryScheduleDate(string? date, out DateOnly day) =>
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
        && day > DateOnly.MinValue && day < DateOnly.MaxValue;

    [HttpPost("/staff/reservations/{id}/move"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Move(string id, long? revision, string commandId, DateOnly? date, TimeOnly? startTime,
        string? resourceId, string? sourceResourceId, CancellationToken ct, bool confirmVipUpgrade = false, decimal? agreedVipPrice = null)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor)) { return Forbid(); }
        if (!ModelState.IsValid || revision is null || date is null || startTime is null) { return BadRequest(new { error = "Reload the schedule and choose a valid time." }); }
        try
        {
            await reservations.MoveStaffBookingAsync(id, revision.Value, commandId, date.Value, startTime.Value, actor, ct,
                resourceId, sourceResourceId, confirmVipUpgrade, agreedVipPrice);
            new ToastNotice("success", confirmVipUpgrade ? "Booking upgraded to VIP" : "Booking moved", date.Value.ToString("d MMM") + " at " + startTime.Value.ToString("h:mm tt"),
                Url.Action(nameof(Details), new { id, date = date.Value.ToString("yyyy-MM-dd") }), "View booking").Store(TempData);
            return Json(new { redirect = Url.Action(nameof(Index), new { date = date.Value.ToString("yyyy-MM-dd") }) });
        }
        catch (ReservationValidationException error) { return Conflict(new { error = error.Message }); }
    }

    [HttpPost("/staff/reservations/batch-move"), ValidateAntiForgeryToken]
    public async Task<IActionResult> BatchMove(List<StaffBatchMoveItem> bookings, string commandId, DateOnly? date,
        int offsetMinutes, CancellationToken ct)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor)) { return Forbid(); }
        if (!ModelState.IsValid || date is null)
        {
            return BadRequest(new { error = "Reload the schedule and choose a valid time." });
        }
        try
        {
            await reservations.MoveStaffBatchAsync(bookings, commandId, date.Value, offsetMinutes, actor, ct);
            new ToastNotice("success", "Bookings moved", $"{bookings.Count} reservations moved together.").Store(TempData);
            return Json(new { redirect = Url.Action(nameof(Index), new { date = date.Value.ToString("yyyy-MM-dd") }) });
        }
        catch (ReservationValidationException error) { return Conflict(new { error = error.Message }); }
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? date, string? reference, CancellationToken ct, string? customerProfileId = null, string? view = null)
    {
        if (view == "timeline") { Response.Cookies.Delete(ScheduleListPreference); }
        var today = Today;
        var validDate = TryScheduleDate(date, out var selected);
        var day = validDate ? selected : today;
        var dateError = date is not null && !validDate ? "Choose a valid date. Showing today’s schedule." : null;
        if (dateError is not null) { new ToastNotice("warning", "Invalid date", dateError).Store(TempData); }
        var lookup = await LookupBookingsAsync(day, Request.Query["reservation_id"].FirstOrDefault() ?? reference, ct);

        var bays = await reservations.GetStaffScheduleAsync(day, ct);
        var bookable = bays.Where(bay => bay.Active && bay.Service is ("Regular" or "VIP"))
            .Select(bay => new ResourceDto(bay.Id, bay.Name, bay.Service)).ToArray();
        var bookingForm = NewBookingForm(day, bookable);
        bookingForm.MergedBayIds = await reservations.GetMergedStaffBayIdsAsync(ct);
        if (!string.IsNullOrWhiteSpace(customerProfileId))
        {
            var profile = await customerProfiles.GetAsync(customerProfileId, ct);
            if (profile is null) { return NotFound(); }
            PrefillCustomer(bookingForm, profile);
        }
        var model = new StaffWorkspaceModel(day, today, bays, lookup, dateError, bookingForm,
            User.ManagesVenue() ? NewBlockForm(day, bookable) : null);
        return Request.Headers["X-Staff-Schedule"] == "true" ? PartialView("_StaffSchedule", model) : View(model);
    }

    [HttpGet("/staff/reservations/list")]
    public async Task<IActionResult> List(string? from, string? to, CancellationToken ct, int page = 1, string? status = null)
    {
        if (!Request.Query.ContainsKey("from") && !Request.Query.ContainsKey("to"))
        {
            from = to = Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        var model = new StaffScheduleList(from ?? "", to ?? "", page, [], 0, Status: status);
        if (!TryScheduleDate(from, out var start) || !TryScheduleDate(to, out var end))
        {
            return View(model with { Error = "Choose a valid start date and end date." });
        }
        if (!ModelState.IsValid) { return View(model with { Error = "Choose a valid page." }); }
        try
        {
            var (bookings, total) = await reservations.GetScheduleListAsync(start, end, page, ct, status);
            if (page > 1 && bookings.Count == 0)
            {
                return RedirectToAction(nameof(List), new { from, to, page = Math.Max(1, (total + 19) / 20), status, customerProfileId = Request.Query["customerProfileId"].FirstOrDefault() });
            }
            await SetCustomerAvatarsAsync(bookings.Select(booking => booking.Id).ToArray(), ct);
            var selectedList = Url.Action(nameof(List), new { from, to, page, status })!;
            ViewData["ScheduleListPreference"] = selectedList;
            Response.Cookies.Append(ScheduleListPreference, selectedList,
                new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = Request.IsHttps });
            return View(model with { Bookings = bookings, Total = total });
        }
        catch (ReservationValidationException invalid) { return View(model with { Error = invalid.Message }); }
    }

    [HttpGet("/staff/reservations/search")]
    public async Task<IActionResult> Search(string? date, string? reference, CancellationToken ct) =>
        PartialView("_StaffSearchResults", await LookupBookingsAsync(TryScheduleDate(date, out var day) ? day : Today, Request.Query["reservation_id"].FirstOrDefault() ?? reference, ct));

    private async Task<StaffBookingLookup> LookupBookingsAsync(DateOnly day, string? reference, CancellationToken ct)
    {
        var search = reference?.Trim() ?? "";
        if (search.Length > 100) { return new(day, search[..100], [], "Enter a reservation ID or guest name of 100 characters or fewer."); }
        if (search.Length == 0) { return new(day, "", [], null); }
        var matches = await reservations.SearchStaffBookingsAsync(search, ct);
        return new(day, search, matches, matches.Count == 0 ? "No booking matches that reservation ID or guest name." : null);
    }

    [HttpGet("/staff/reservations/new/customers"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> BookingCustomers(string? search, CancellationToken ct)
    {
        var term = search?.Trim() ?? "";
        if (term.Length is < 2 or > 100) { return BadRequest(); }
        var matches = await reservations.SearchCustomersAsync(term, 1, ct);
        return Json(matches.Items.Where(customer => customer.CustomerId is not null).Take(8)
            .Select(customer => new
            {
                key = customer.BookingId,
                customer.CustomerId,
                customer.FirstName,
                customer.LastName,
                customer.Phone,
                customer.Address,
                customer.Birthdate
            }));
    }

    [HttpGet("/staff/reservations/new/deposit-quote"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> StaffDepositQuote(string service, DateOnly date, TimeOnly startTime, int durationMinutes,
        int bays, CancellationToken ct, string[]? resourceIds = null)
    {
        if (!ModelState.IsValid || date == DateOnly.MinValue) { return BadRequest(); }
        try
        {
            var quote = await reservations.GetStaffBookingDepositQuoteAsync(service, date, startTime, durationMinutes, bays, ct, resourceIds);
            return Json(new { quote.Total, quote.DepositAmount });
        }
        catch (ReservationValidationException error) { return BadRequest(new { error = error.Message }); }
    }

    [HttpGet("/staff/reservations/new")]
    public async Task<IActionResult> Create(string? date, CancellationToken ct, string? customerProfileId = null)
    {
        var day = DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var selected)
            ? selected : (DateOnly?)null;
        var form = NewBookingForm(day, await reservations.GetCatalogAsync(ct));
        form.MergedBayIds = await reservations.GetMergedStaffBayIdsAsync(ct);
        if (!string.IsNullOrWhiteSpace(customerProfileId))
        {
            var profile = await customerProfiles.GetAsync(customerProfileId, ct);
            if (profile is null) { return NotFound(); }
            PrefillCustomer(form, profile);
        }
        return View(form);
    }

    private static void PrefillCustomer(StaffBookingForm form, CustomerProfile profile)
    {
        form.ExistingCustomer = true;
        form.CustomerProfileId = profile.Id;
        form.SelectedCustomerName = $"{profile.FirstName} {profile.LastName}";
        form.FirstName = profile.FirstName;
        form.LastName = profile.LastName;
        form.Phone = ContactRules.PhoneDigits(profile.Phone);
        form.Address = profile.Address ?? "";
        form.Birthdate = profile.Birthdate;
    }

    [HttpPost("/staff/reservations/new"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(StaffBookingForm form, CancellationToken ct)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor))
        {
            return Forbid();
        }

        var profile = form.ExistingCustomer && !string.IsNullOrWhiteSpace(form.CustomerProfileId)
            ? await customerProfiles.GetAsync(form.CustomerProfileId, ct) : null;
        form.SelectedCustomerName = profile is null ? null : $"{profile.FirstName} {profile.LastName}";
        string? error = form.ExistingCustomer && profile is null ? "Select an existing customer from the search results."
            : ModelState.Values.SelectMany(value => value.Errors).Select(issue => issue.ErrorMessage).FirstOrDefault(message => message.Length > 0);
        if (ModelState.IsValid && error is null)
        {
            try
            {
                var bays = form.ResourceIds.Length > 0 ? form.ResourceIds : [form.ResourceId ?? ""];
                var request = new StaffBookingRequest(bays[0], form.Date!.Value, form.StartTime!.Value,
                    form.DurationMinutes, form.FirstName, form.LastName, form.Phone, form.Attendees, form.Source, form.IdempotencyKey)
                {
                    CustomerProfileId = profile?.Id,
                    AdditionalResourceIds = bays.Length > 1 ? bays[1..] : null,
                    Birthdate = form.Birthdate,
                    Address = form.Address,
                    NonPlayerGuests = form.NonPlayerGuests
                };
                var saved = await reservations.CreateStaffBookingAsync(request, actor, ct);
                var date = form.Date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var awaitingDeposit = saved.PaymentStatus == "AwaitingDeposit";
                new ToastNotice("success", awaitingDeposit ? "Booking held for deposit" : "Booking confirmed", saved.Reference,
                    Url.Action(nameof(Details), new { id = saved.Id, date }), "View booking").Store(TempData);
                if (Request.Headers.Accept == "application/json")
                {
                    return Json(new { redirect = Url.Action(nameof(Index), new { date }) });
                }
                return RedirectToAction(nameof(Index), new { date });
            }
            catch (ReservationValidationException invalid) { error = invalid.Message; }
        }

        error ??= "Check the selected bays, date, time, guest details, and party size.";
        if (Request.Headers.Accept == "application/json")
        {
            return UnprocessableEntity(new { error });
        }

        ModelState.AddModelError("", error);
        form.Bays = await reservations.GetCatalogAsync(ct);
        form.MergedBayIds = await reservations.GetMergedStaffBayIdsAsync(ct);
        form.Today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), ReservationRules.Manila).DateTime);
        return View(form);
    }

    [Authorize(Roles = StaffRoles.VenueManagement), HttpGet("/staff/reservations/blocks/new")]
    public async Task<IActionResult> CreateBlock(string? date, CancellationToken ct, bool wholeDay = false)
    {
        var day = DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var selected)
            ? selected : (DateOnly?)null;
        var form = NewBlockForm(day, await reservations.GetCatalogAsync(ct));
        form.WholeDay = wholeDay;
        if (wholeDay) { form.ResourceId = "*"; }
        return View(form);
    }

    [Authorize(Roles = StaffRoles.VenueManagement), HttpPost("/staff/reservations/blocks/new"), ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateBlock(StaffBlockForm form, CancellationToken ct)
    {
        if (form.WholeDay && form.Date is { } day)
        {
            form.StartTime = new TimeOnly(ReservationRules.OpeningHour(day.DayOfWeek), 0);
            form.DurationMinutes = 1440 - form.StartTime.Value.Hour * 60;
            ModelState.Remove(nameof(form.StartTime));
            ModelState.Remove(nameof(form.DurationMinutes));
        }
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor)) { return Forbid(); }
        string? error = null;
        if (ModelState.IsValid)
        {
            try
            {
                await reservations.CreateScheduleBlockAsync(new StaffBlockRequest(form.ResourceId, form.Date!.Value,
                    form.StartTime!.Value, form.DurationMinutes, form.Reason, form.IdempotencyKey, form.WholeDay), actor, ct);
                new ToastNotice("success", form.WholeDay ? "Day blocked" : "Time blocked", "The selected bays are unavailable for bookings during this period.").Store(TempData);
                var date = form.Date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (Request.Headers.Accept == "application/json")
                {
                    return Json(new { redirect = Url.Action(nameof(Index), new { date }) });
                }
                return RedirectToAction(nameof(Index), new { date });
            }
            catch (ReservationValidationException invalid) { error = invalid.Message; }
        }
        error ??= "Check the bay, date, time, duration and reason.";
        if (Request.Headers.Accept == "application/json") { return UnprocessableEntity(new { error }); }
        ModelState.AddModelError("", error);
        form.Bays = await reservations.GetCatalogAsync(ct);
        form.Today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), ReservationRules.Manila).DateTime);
        return View(form);
    }

    [Authorize(Roles = StaffRoles.VenueManagement), HttpGet("/staff/reservations/blocks/{id}")]
    public async Task<IActionResult> Block(string id, CancellationToken ct)
    {
        var block = await reservations.GetScheduleBlockAsync(id, ct);
        return block is null ? NotFound() : View(new ReleaseBlockForm { Block = block });
    }

    [Authorize(Roles = StaffRoles.VenueManagement), HttpPost("/staff/reservations/blocks/{id}/release"), ValidateAntiForgeryToken]
    public async Task<IActionResult> ReleaseBlock(string id, ReleaseBlockForm form, CancellationToken ct)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor)) { return Forbid(); }
        form.Block = await reservations.GetScheduleBlockAsync(id, ct);
        if (form.Block is null) { return NotFound(); }
        if (ModelState.IsValid)
        {
            try
            {
                if (!await reservations.ReleaseScheduleBlockAsync(id, form.Reason, actor, ct)) { return NotFound(); }
                new ToastNotice(form.Block.ReleasedUtc is null ? "success" : "info",
                    form.Block.ReleasedUtc is null ? "Time block released" : "Time block already released", form.Block.Location).Store(TempData);
                return RedirectToAction(nameof(Block), new { id });
            }
            catch (ReservationValidationException error) { ModelState.AddModelError("", error.Message); }
        }
        return View("Block", form);
    }

    private StaffBlockForm NewBlockForm(DateOnly? selected, IReadOnlyList<ResourceDto> bays)
    {
        var booking = NewBookingForm(selected, bays);
        return new StaffBlockForm
        {
            Date = booking.Date,
            Today = booking.Today,
            StartTime = booking.StartTime,
            Bays = bays,
            IdempotencyKey = Guid.NewGuid().ToString("N")
        };
    }

    private StaffBookingForm NewBookingForm(DateOnly? selected, IReadOnlyList<ResourceDto> bays)
    {
        var now = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), ReservationRules.Manila);
        var today = DateOnly.FromDateTime(now.DateTime);
        var day = selected.HasValue && selected.Value >= today && selected.Value < DateOnly.MaxValue ? selected.Value : today;
        var opening = ReservationRules.OpeningHour(day.DayOfWeek);
        var start = day == today && now.Hour >= opening
            ? new TimeOnly(now.Hour, now.Minute / 30 * 30)
            : new TimeOnly(opening, 0);
        return new StaffBookingForm
        {
            Date = day,
            Today = today,
            StartTime = start,
            Bays = bays,
            IdempotencyKey = Guid.NewGuid().ToString("N")
        };
    }

    [HttpGet("/staff/review-queue/counts")]
    public async Task<IActionResult> Counts([FromServices] NotificationDeliveryService delivery, CancellationToken ct)
    {
        var counts = await reservations.GetReviewCountsAsync(ct);
        if (User.FindFirstValue(ClaimTypes.NameIdentifier) is not string staffId)
        {
            return Json(counts);
        }
        var adminCounts = new Dictionary<string, long>(counts)
        {
            ["notifications"] = await delivery.CountUnreadAsync(staffId, ct, operational: !User.IsInRole(StaffRoles.Admin))
        };
        return Json(adminCounts);
    }

    [HttpGet("/staff/review-queue/{section?}", Name = "staff-review-section")]
    [HttpGet("/BookingReview/Queue")]
    public async Task<IActionResult> Queue(string? section, string? filter, string? date, string? day, string? sort, CancellationToken ct, int page = 1,
        string? reference = null)
    {
        var cancellationSection = section ?? filter;
        if (StaffReviewQueue.IsCancellationSection(cancellationSection))
        {
            return RedirectToAction(nameof(Cancellations), new { date, day, sort, view = StaffReviewQueue.CancellationView(cancellationSection), page = page > 1 ? (int?)page : null });
        }
        if (section == "closed" || section is null && filter is not null)
        {
            return RedirectToRoute("staff-review-section", new { section = StaffReviewQueue.SectionKey(section ?? filter), date, day, sort, page = page > 1 ? (int?)page : null });
        }
        if (section is not null && !StaffReviewQueue.Sections.Any(page => page.Key == section)) { return NotFound(); }
        if (section == "settlement")
        {
            reference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
            if (reference is { Length: > 100 }) { return BadRequest("Enter a reservation ID or guest name of up to 100 characters."); }
            page = Math.Clamp(page, 1, 1000);
            var rows = await reservations.GetSettlementQueueAsync(reference, page, ct);
            var checkedIn = await reservations.GetCheckedInForSettlementAsync(reference, ct);
            return View("SettlementQueue", new StaffSettlementQueue(rows.Take(20).ToArray(), checkedIn, reference, page,
                rows.Count > 20 && page < 1000, clock.GetUtcNow().UtcDateTime));
        }
        var queue = await LoadQueueAsync(section, day, sort, ct, Math.Clamp(page, 1, 1000));
        await SetCustomerAvatarsAsync(queue.Items.Select(booking => booking.Id).ToArray(), ct);
        return View(queue);
    }

    [HttpGet("/staff/cancellations")]
    public async Task<IActionResult> Cancellations(string? day, string? sort, CancellationToken ct, int page = 1, string? view = null, string? selection = null)
    {
        if (selection is "all-deadline" or "all-session" or "cancelled-deadline" or "cancelled-session" or "requests-deadline" or "requests-session")
        {
            view = selection.Split('-')[0];
            sort = selection.EndsWith("-session", StringComparison.Ordinal) ? "session" : "deadline";
        }
        var section = view switch { "all" => "all-cancellations", "requests" => "cancellation-requests", _ => "cancellations" };
        var queue = await LoadQueueAsync(section, day, sort, ct, Math.Clamp(page, 1, 1000));
        await SetCustomerAvatarsAsync(queue.Items.Select(booking => booking.Id).ToArray(), ct);
        return View("Queue", queue);
    }

    private async Task SetCustomerAvatarsAsync(string[] bookingIds, CancellationToken ct)
    {
        if (bookingIds.Length == 0) { return; }
        try
        {
            var links = await reservations.GetCustomerAccountLinksAsync(bookingIds, ct);
            var photos = await accounts.ProfilePhotoIdsAsync(links.Values, ct);
            ViewData["CustomerAvatars"] = links.Where(link => photos.Contains(link.Value)).ToDictionary(
                link => link.Key, link => Url.RouteUrl("staff-account-avatar", new { accountId = link.Value }));
        }
        catch (Exception error) when (HoleInHub.Business.Services.ServiceAvailability.Translate(error) is not null)
        {
            // Initials remain available when the photo lookup is unavailable.
        }
    }

    private async Task<StaffReviewQueue> LoadQueueAsync(string? filter, string? day, string? sort, CancellationToken ct, int page = 0)
    {
        var section = StaffReviewQueue.SectionKey(filter);
        if (section == "settlement")
        {
            return new StaffReviewQueue([], section, null, "", clock.GetUtcNow().UtcDateTime) { Page = page };
        }
        var validDay = TryScheduleDate(day, out var selected);
        var items = section == "expired"
            ? await reservations.GetExpiredRequestsAsync(validDay ? selected : null, ct, page, sort == "session")
            : await reservations.GetReviewQueueAsync(ct, section == "cancellations" ? "cancelled" : section == "cancellation-requests" ? "cancellations" : section,
                validDay ? selected : null, sort == "session", page);
        return new(page > 0 ? items.Take(20).ToArray() : items, section, validDay ? day : null, sort == "session" ? sort : "deadline", clock.GetUtcNow().UtcDateTime)
        { Page = page, HasMore = page > 0 && items.Count > 20 && page < 1000 };
    }

    [HttpGet]
    public async Task<IActionResult> Details(string id, string? date, bool fromQueue, string? filter, string? day, string? sort, CancellationToken ct, string? customerId = null, string? customerView = null, int customerPage = 1, int page = 1)
    {
        ViewData["CustomerId"] = customerId is { Length: > 0 and <= 100 } ? customerId : null;
        ViewData["CustomerView"] = customerView == "upcoming" ? "upcoming" : null;
        ViewData["CustomerPage"] = Math.Clamp(customerPage, 1, 1000);
        ViewData["ScheduleListUrl"] = ScheduleListReturn();
        var context = await reservations.GetStaffReviewAsync(id, ct);
        if (context is null)
        {
            return NotFound();
        }
        await SetCustomerAvatarsAsync([context.Booking.Id], ct);
        ViewData["ChangeBays"] = await reservations.GetScheduleChangeBaysAsync(context.Booking, ct);
        var queue = fromQueue ? await LoadQueueAsync(filter, day, sort, ct, Math.Clamp(page, 1, 1000))
            : new StaffReviewQueue([], StaffReviewQueue.DefaultSection, null, "deadline", clock.GetUtcNow().UtcDateTime);
        var ids = queue.Visible.Select(x => x.Id).ToList();
        var position = ids.IndexOf(id);
        var startDay = DateOnly.FromDateTime(StaffReviewQueue.Local(context.Booking.StartUtc));
        var bays = await reservations.GetStaffScheduleAsync(startDay, ct);
        var previous = position > 0 ? ids[position - 1] : null;
        var next = position + 1 < ids.Count ? ids[position + 1] : null;
        var previousPage = queue.Page;
        var nextPage = queue.Page;
        if (position == 0 && queue.Page > 1)
        {
            previousPage--;
            previous = (await LoadQueueAsync(filter, day, sort, ct, previousPage)).Items.LastOrDefault()?.Id;
        }
        if (position >= 0 && position == ids.Count - 1 && queue.HasMore)
        {
            nextPage++;
            next = (await LoadQueueAsync(filter, day, sort, ct, nextPage)).Items.FirstOrDefault()?.Id;
        }
        if (context.Booking.ClassSessionId is string classId) { ViewData["AttendanceClass"] = await reservations.StaffClassSessionAsync(classId, ct); }
        return View(new StaffReviewDetail(context, queue, bays.Where(bay => context.Booking.ResourceIds.Contains(bay.Id)).ToArray(), fromQueue, date,
            previous, next)
        { PreviousPage = previousPage, NextPage = nextPage });
    }

    [HttpGet("/staff/reservations/{id}/actions")]
    public async Task<IActionResult> Actions(string id, string? date, string? filter, string? day, string? sort, CancellationToken ct, bool drawer = false, int page = 1)
    {
        ViewData["QueueActions"] = !drawer;
        var result = await Details(id, date, !drawer, filter, day, sort, ct, page: page);
        return result is ViewResult { Model: StaffReviewDetail detail }
            ? PartialView(drawer ? "_StaffDrawerActions" : "_ReviewDecision", detail) : result;
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DecideChange(string id, string proposalId, long? expectedRevision,
        string decision, string[] resources, string? reason, string? date, CancellationToken ct,
        bool fromQueue = false, string? day = null, string? sort = null, bool returnToQueue = false, int? page = null, bool confirmCoach = false)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor)) { return Forbid(); }
        if (!expectedRevision.HasValue || decision is not ("approve" or "decline")) { return BadRequest(); }
        var approved = decision == "approve";
        var queueAction = fromQueue && returnToQueue;
        try
        {
            var receipt = await reservations.DecideScheduleChangeAsync(id, proposalId, expectedRevision.Value, approved,
                resources, actor, reason, ct, confirmCoach);
            var start = StaffReviewQueue.Local(receipt.StartUtc);
            var end = StaffReviewQueue.Local(receipt.EndUtc);
            var interval = $"{start:d MMM, h:mm tt}–{(start.Date == end.Date ? end.ToString("h:mm tt") : end.ToString("d MMM, h:mm tt"))}";
            var title = approved ? "Reservation change approved" : "Reservation change declined";
            var message = $"{receipt.Reference} · {(approved ? interval : $"Original time kept: {interval}")}";
            new ToastNotice("success", title, message).Store(TempData);
            if (queueAction) { return RedirectToRoute("staff-review-section", new { section = "changes", date, day, sort, page }); }
        }
        catch (ReservationValidationException error)
        {
            new ToastNotice("warning", "Reservation change not saved", error.Message).Store(TempData);
        }
        return RedirectToAction(nameof(Details), new { id, date, fromQueue, filter = fromQueue ? "changes" : null, day, sort, page, returnSchedule = ScheduleListReturn() });
    }

    [Authorize(Roles = StaffRoles.VenueManagement), HttpPost("/staff/reservations/{id}/staff-deposit"), ValidateAntiForgeryToken]
    public async Task<IActionResult> StaffDeposit(string id, decimal? amount, string? method, string? paymentReference, bool retry,
        [FromServices] IPosDepositClient pos, CancellationToken ct, string? date, bool fromQueue, string? filter, string? day, string? sort, int? page)
    {
        if (!reservations.StaffDepositReceiptsEnabled) { return NotFound(); }
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor)) { return Forbid(); }
        var result = !ModelState.IsValid ? StaffDepositDelivery.Invalid
            : retry ? await reservations.SendStaffDepositAsync(id, pos, ct)
            : await reservations.RecordStaffDepositAsync(id, amount ?? 0, method, paymentReference, actor, pos, ct);
        if (result == StaffDepositDelivery.Missing) { return NotFound(); }
        var toast = result switch
        {
            StaffDepositDelivery.Sent => new ToastNotice("success", "Deposit recorded", "The receipt is on file and POS delivery is complete."),
            StaffDepositDelivery.Pending => new ToastNotice("warning", "Receipt saved", "POS has not acknowledged the deposit. Retry delivery from this booking."),
            StaffDepositDelivery.Recorded => new ToastNotice("success", "Receipt saved", "Review the deposit status on this booking."),
            StaffDepositDelivery.Invalid => new ToastNotice("warning", "Check the receipt", "Enter the exact amount, payment method, and original reference. The booking needs a customer name and phone."),
            StaffDepositDelivery.Unavailable => new ToastNotice("warning", "Deposit recording unavailable", "Ask the administrator to apply the database update."),
            _ => new ToastNotice("warning", "Deposit could not be recorded", "Check the amount due and whether this receipt or booking already has deposit evidence.")
        };
        toast.Store(TempData);
        return RedirectToAction(nameof(Details), new { id, date, fromQueue, filter, day, sort, page, returnSchedule = ScheduleListReturn() });
    }

    [Authorize(Roles = StaffRoles.VenueManagement), HttpPost("/staff/reservations/{id}/staff-refund"), ValidateAntiForgeryToken]
    public async Task<IActionResult> StaffRefund(string id, decimal? amount, string? refundReference, CancellationToken ct,
        string? date, bool fromQueue, string? filter, string? day, string? sort, int? page)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor)) { return Forbid(); }
        var result = ModelState.IsValid
            ? await reservations.RecordStaffRefundAsync(id, amount ?? 0, refundReference, actor, ct)
            : PosDepositResult.Invalid;
        if (result == PosDepositResult.Missing) { return NotFound(); }
        var notice = result == PosDepositResult.Refunded
            ? new ToastNotice("success", "Deposit refund recorded", "The refunded deposit now appears on the reservation and in Transactions.")
            : new ToastNotice("warning", "Refund could not be recorded", "Check the original deposit amount and the refund receipt. The booking must be cancelled.");
        notice.Store(TempData);
        return RedirectToAction(nameof(Details), new { id, date, fromQueue, filter, day, sort, page, returnSchedule = ScheduleListReturn() });
    }

    [HttpPost("/staff/reservations/{id}/check-pos"), ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckPos(string id, [FromServices] IPosCheckoutClient pos, CancellationToken ct,
        string? date, bool fromQueue = false, string? filter = null, string? day = null, string? sort = null, int? page = null,
        string? reference = null)
    {
        var result = await reservations.CheckPosCheckoutAsync(id, pos, ct);
        if (result == SettlementConfirmation.Missing) { return NotFound(); }
        var toast = result switch
        {
            SettlementConfirmation.Recorded => new ToastNotice("success", "POS settlement confirmed", "You can complete checkout."),
            SettlementConfirmation.Unsettled => new ToastNotice("warning", "Balance still open", "Check again after POS settles all linked bills."),
            SettlementConfirmation.AwaitingPosConfirmation => new ToastNotice("warning", "POS reports all bills paid", "Settlement confirmation is pending. Refresh the reservation or ask a supervisor to have the POS team replay the original confirmation."),
            SettlementConfirmation.PosMissing => new ToastNotice("warning", "Reservation missing in POS", "Check that the POS bills use this reservation ID."),
            SettlementConfirmation.PosUnavailable => new ToastNotice("warning", "POS check unavailable", "Try again or contact a supervisor."),
            SettlementConfirmation.Disabled => new ToastNotice("warning", "POS settlement is disabled", "Contact a supervisor to reconcile this visit."),
            SettlementConfirmation.Invalid => new ToastNotice("warning", "POS confirmation could not be verified", "Contact a supervisor to check the POS record."),
            _ => new ToastNotice("warning", "Booking changed", "Review the latest booking details before trying again.")
        };
        toast.Store(TempData);
        return RedirectToAction(nameof(Details), new { id, date, fromQueue, filter, day, sort, page, reference, returnSchedule = ScheduleListReturn() });
    }

    [HttpPost("/staff/reservations/{id}/attendance"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Attendance(string id, StaffAttendanceForm form, string? date, CancellationToken ct,
        bool fromQueue = false, string? filter = null, string? day = null, string? sort = null, int? page = null, string? reference = null)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor)) { return Forbid(); }
        if (ModelState.IsValid)
        {
            try
            {
                static DateTime? ManilaUtc(DateTime? local) => local.HasValue
                    ? TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local.Value, DateTimeKind.Unspecified), ReservationRules.Manila) : null;
                var result = await reservations.RecordAttendanceAsync(new AttendanceCommand(id, form.Action,
                    form.ExpectedRevision!.Value, form.CommandId, form.Reason, form.CorrectedStatus,
                    ManilaUtc(form.ArrivalLocal), ManilaUtc(form.DepartureLocal), form.ExtensionMinutes), actor, ct);
                if (result == AttendanceResult.NotFound) { return NotFound(); }
                if (result is AttendanceResult.Applied or AttendanceResult.AlreadyApplied or AttendanceResult.Stale)
                {
                    var toast = result switch
                    {
                        AttendanceResult.Stale => new ToastNotice("warning", "Booking changed", "Review the latest details before trying again."),
                        AttendanceResult.AlreadyApplied => new ToastNotice("info",
                            form.Action == "check-in" ? "Guest already checked in"
                                : form.Action == "check-out" ? "Guest already checked out" : "Action already saved"),
                        _ when form.Action == "no-show" => new ToastNotice("success", "Marked as no-show", "Remaining bay time was released."),
                        _ when form.Action == "correct" => new ToastNotice("success", "Attendance corrected"),
                        _ when form.Action == "end-session" => new ToastNotice("success", "Session ended", "Bays released. Final checkout requires POS settlement."),
                        _ when form.Action == "complete-checkout" => new ToastNotice("success", "Checkout completed"),
                        _ when form.Action == "extend" => new ToastNotice("success", "Session extended"),
                        _ when form.Action == "check-in" => new ToastNotice("success", "Guest checked in"),
                        _ => new ToastNotice("success", "Guest checked out", "Remaining bay time was released.")
                    };
                    toast.Store(TempData);
                    return RedirectToAction(nameof(Details), new { id, date, fromQueue, filter, day, sort, page, reference, returnSchedule = ScheduleListReturn() });
                }
                ModelState.AddModelError("", "This action is unavailable for the current state, session time or bay availability. Review the latest booking details.");
            }
            catch (ReservationValidationException error) { ModelState.AddModelError("", error.Message); }
        }
        var resultPage = await Details(id, date, fromQueue, filter, day, sort, ct, page: page ?? 1);
        return resultPage is ViewResult { Model: StaffReviewDetail detail }
            ? View("Details", detail with { AttendanceForm = form }) : resultPage;
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Decide(string id, string decision, string? reason, string? reasonChoice, string? date, bool fromQueue,
        string? filter, string? day, string? sort, long? expectedRevision, CancellationToken ct, bool returnToQueue = false,
        BayParticipants[]? participants = null, int? page = null)
    {
        if (!expectedRevision.HasValue || expectedRevision.Value < 0) { return BadRequest(); }
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor)) { return Forbid(); }
        if (decision == "staff-cancel" && !User.ManagesVenue()) { return Forbid(); }
        if (decision is not ("approve" or "reject" or "coach" or "cancel" or "staff-cancel" or "keep" or "reschedule"))
        {
            return BadRequest();
        }

        try
        {
            if (decision == "approve" && !ModelState.IsValid)
            { throw new ReservationValidationException("Enter whole numbers for players and non-players on each bay."); }
            if (decision == "reject" && reasonChoice is ("Bay unavailable" or "Outside operating hours" or "Can’t reach customer"))
            {
                reason = string.IsNullOrWhiteSpace(reason) ? reasonChoice : $"{reasonChoice}. {reason.Trim()}";
            }
            string? rebookUrl = null;
            if (decision == "reschedule")
            {
                if (!Uri.TryCreate(emailOptions.Value.PublicBaseUrl, UriKind.Absolute, out var baseUrl)
                    || baseUrl.Scheme != Uri.UriSchemeHttps && !(baseUrl.IsLoopback && baseUrl.Scheme == Uri.UriSchemeHttp))
                {
                    throw new ReservationValidationException("Set the public booking URL before sending a reschedule request.");
                }
                rebookUrl = new Uri(baseUrl, Url.Action("Create", "Reservations")!).AbsoluteUri;
            }
            var changed = await reservations.ReviewAsync(id, decision, actor, ct, reason, expectedRevision, rebookUrl, participants);
            var toast = changed ? decision switch
            {
                "approve" => new ToastNotice("success", "Booking approved"),
                "reject" => new ToastNotice("success", "Booking rejected"),
                "coach" => new ToastNotice("success", "Coach confirmation recorded"),
                "cancel" => new ToastNotice("success", "Cancellation approved", "The reserved bay time was released."),
                "staff-cancel" => new ToastNotice("success", "Reservation cancelled", "The reserved bay time was released."),
                "keep" => new ToastNotice("success", "Cancellation declined", "The reservation remains scheduled."),
                _ => new ToastNotice("success", "Reschedule requested")
            } : new ToastNotice("warning", "Booking changed", "Review the latest details before trying again.");
            toast.Store(TempData);
            if (changed && fromQueue && returnToQueue && filter is not null && StaffReviewQueue.IsCancellationSection(filter) && (decision is "cancel" or "keep"))
            {
                return RedirectToAction(nameof(Cancellations), new { date, day, sort, page, view = StaffReviewQueue.CancellationView(filter) });
            }
        }
        catch (ReservationValidationException error)
        {
            new ToastNotice("warning", "Decision not saved", error.Message).Store(TempData);
        }
        return RedirectToAction(nameof(Details), new { id, date, fromQueue = fromQueue ? true : (bool?)null, filter, day, sort, page, returnSchedule = ScheduleListReturn() });
    }
}
