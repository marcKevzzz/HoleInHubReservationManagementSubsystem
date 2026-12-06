const { test, expect } = require('@playwright/test');
const { randomUUID } = require('node:crypto');
const { signInManager, verificationCode } = require('./fixture.cjs');

test('selects a continuous booking across noon without crossing a gap', async ({ page }, info) => {
    const bay = { id: 'bay-2', maxTotalGuests: 8 };
    await page.route('**/Reservations/BayDay?*', route =>
        route.fulfill({ json: Object.fromEntries([690, 720, 750, 780, 810, 870].map(minute => [minute, [bay.id]])) }));
    await page.route('**/Reservations/CheckAvailability?*', route =>
        route.fulfill({ json: [{ resource: bay, available: true }] }));
    await page.goto('/Reservations/Create?service=Regular');
    await page.locator('#booking-browse').click();
    await page.locator('#step-next').click();
    await page.getByRole('button', { name: 'Next month' }).click();
    await page.locator('#calendar-days button:enabled').first().click();
    await expect(page.getByRole('tab', { name: 'All day' })).toHaveAttribute('aria-selected', 'true');

    const first = page.locator('#time-slots [data-minute="690"]');
    const last = page.locator('#time-slots [data-minute="810"]');
    if (info.project.use.hasTouch) {
        await first.tap();
        await last.tap();
    } else {
        await first.hover();
        await page.mouse.down();
        await last.hover();
        await page.mouse.up();
    }
    await expect(page.locator('[name=StartTime]')).toHaveValue('11:30');
    await expect(page.locator('[name=DurationMinutes]')).toHaveValue('150');
    await expect(page.locator('#time-slots [aria-pressed="true"]')).toHaveCount(5);

    await page.locator('#time-slots [data-minute="870"]').click();
    await expect(page.getByText('Choose a continuous time range with an available bay.')).toBeVisible();
    await expect(page.locator('[name=DurationMinutes]')).toHaveValue('150');
    const clear = page.getByRole('button', { name: 'Clear selected time' });
    const tabsBox = await page.getByRole('tablist', { name: 'Time of day' }).boundingBox();
    const clearBox = await clear.boundingBox();
    expect(clearBox.x).toBeGreaterThanOrEqual(tabsBox.x + tabsBox.width);
    expect(Math.abs(clearBox.y + clearBox.height - (tabsBox.y + tabsBox.height))).toBeLessThanOrEqual(1);
    await expect(page.locator('.time-period-bar')).toHaveCSS('border-bottom-width', '1px');
    await clear.click();
    await expect(page.locator('[name=StartTime]')).toHaveValue('');
});

test('rental dates start without a time and neighboring slots can use different bays', async ({ page }) => {
    await page.route('**/Reservations/BayDay?*', route =>
        route.fulfill({ json: { 840: ['bay-2'], 870: ['bay-3'] } }));
    await page.route('**/Reservations/CheckAvailability?*', route => {
        const query = new URL(route.request().url()).searchParams;
        const id = { '14:00': 'bay-2', '14:30': 'bay-3' }[query.get('startTime')];
        return route.fulfill({ json: id ? [{ resource: { id, maxTotalGuests: 8 }, available: true }] : [] });
    });
    await page.goto('/Reservations/Create?service=Regular');
    await page.locator('#booking-browse').click();
    await page.locator('#step-next').click();
    const start = page.locator('[name=StartTime]');
    await expect(start).toHaveValue('');
    await expect(page.locator('#session-availability')).toHaveText('');
    await page.getByRole('button', { name: 'Next month' }).click();
    const days = page.locator('#calendar-days button:enabled');
    await days.first().click();
    await page.getByRole('tab', { name: 'Afternoon' }).click();
    await page.locator('#time-slots [data-minute="840"]').click();
    await page.locator('#time-slots [data-minute="870"]').click();
    await expect(start).toHaveValue('14:30');
    await expect(page.locator('[name=DurationMinutes]')).toHaveValue('30');
    await days.nth(1).click();
    await expect(start).toHaveValue('');
    await expect(page.locator('#session-availability')).toHaveText('');
});

test('a free half hour can replace an unavailable longer selection', async ({ page }) => {
    const bay = { id: 'bay-2', maxTotalGuests: 8 };
    await page.route('**/Reservations/BayDay?*', async route => {
        await route.fulfill({ json: { 840: [bay.id] } });
    });
    await page.route('**/Reservations/CheckAvailability?*', async route => {
        const query = new URL(route.request().url()).searchParams;
        await route.fulfill({ json: [{ resource: bay, available: query.get('durationMinutes') === '30' }] });
    });
    await page.goto('/Reservations/Create?service=Regular');
    await page.locator('#booking-browse').click();
    await page.locator('#step-next').click();
    await page.getByRole('button', { name: 'Next month' }).click();
    await page.locator('#calendar-days button:enabled').first().click();
    await page.getByRole('tab', { name: 'Afternoon' }).click();
    await page.locator('#time-slots [data-minute="840"]').click();
    await expect(page.locator('[name=DurationMinutes]')).toHaveValue('30');
    await expect(page.locator('#step-next')).toBeEnabled();
    await page.locator('[name=DurationMinutes]').evaluate(field => { field.value = '60'; });
    await page.locator('[name=StartTime]').dispatchEvent('change');
    await expect(page.locator('[name=StartTime]')).toHaveValue('');
    await page.locator('#time-slots [data-minute="840"]').click();
    await expect(page.locator('[name=DurationMinutes]')).toHaveValue('30');
    await expect(page.locator('[name=StartTime]')).toHaveValue('14:00');
});

test('guest receives a receipt and the approved reservation is visible to the guest', async ({ page, browser, request }, info) => {
    if (process.env.HIH_REPORT_BENCHMARK === '1') {
        // Before any page visit, confirm the background worker expired the historical pending request.
        const recipient = process.env.HIH_BROWSER_RUN_ID.replaceAll('-', '') + '@browser.example.test';
        await expect.poll(async () => {
            const response = await request.get('http://127.0.0.1:8025/api/v1/search', { params: { query: 'to:' + recipient } });
            return (await response.json()).messages.some(message => message.Subject === 'Reservation request expired');
        }, { timeout: 60_000 }).toBe(true);
    }
    const email = 'guest-' + randomUUID() + '@browser.example.test';
    await page.goto('/Reservations/Create');
    await page.locator('#booking-browse').click();
    await page.locator('#step-next').click();
    // The next calendar month always contains both project-specific future sessions.
    await page.getByRole('button', { name: 'Next month' }).click();
    await page.locator('#calendar-days button:enabled').nth(info.project.name === 'mobile' ? 3 : 2).click();
    await page.getByRole('tab', { name: 'Afternoon' }).click();
    await page.locator('#time-slots [data-minute="840"]').click();
    const availableBay = page.locator('.resource-option:has(input:enabled)').first();
    await expect(availableBay.locator('input')).toBeEnabled();
    await page.locator('#step-next').click();
    await availableBay.click();
    await expect(page.locator('[name=QuoteKey]')).toHaveValue(/.+/);
    await page.locator('#step-next').click();
    await page.locator('#FirstName').fill('Browser');
    await page.locator('#ContactBirthdate').fill('1990-01-01');
    await page.locator('#ContactAddress').fill('Quezon City');
    await page.locator('#LastName').fill('Guest');
    await page.locator('#Phone').fill('09123456789');
    await page.locator('#Email').fill(email);
    await page.locator('#ContactBirthdate').fill('1990-01-02');
    await page.locator('#ContactAddress').fill('Quezon City');
    const totalLimit = Number(await availableBay.locator('input').getAttribute('data-max-guests'));
    await expect(page.locator('.booking-guest-counts')).toContainText('Include non-playing guests in your total.');
    await expect(page.locator('#NonPlayerGuests')).toBeVisible();
    const birthdate = await page.locator('#ContactBirthdate').boundingBox();
    const address = await page.locator('#ContactAddress').boundingBox();
    expect(Math.abs(birthdate.y - address.y)).toBeLessThanOrEqual(1);
    expect(address.x).toBeGreaterThan(birthdate.x + birthdate.width);
    await page.locator('#Attendees').fill(String(totalLimit));
    await page.locator('#NonPlayerGuests').fill(String(totalLimit));
    await page.locator('#NonPlayerGuests').blur();
    await expect(page.locator('#NonPlayerGuests-feedback')).toContainText(String(totalLimit - 1));
    await page.locator('#NonPlayerGuests').fill('4');
    const privacy = page.getByRole('checkbox', { name: /privacy policy/i });
    await privacy.focus();
    await page.keyboard.press('Space');
    await expect(privacy).toBeChecked();
    await page.locator('#step-next').click();
    await expect(page.locator('#review-selection')).toContainText('Browser Guest');
    await page.getByRole('button', { name: 'Submit reservation' }).click();
    await expect(page.getByLabel('Verification code')).toBeVisible();
    await page.getByLabel('Verification code').fill(await verificationCode(request, email));
    async function submitVerifiedBooking() {
        await page.locator('.verification-actions button[type=submit]').first().click();
        await expect(page.getByRole('heading', { name: 'Your reservation' })).toBeVisible();
    }
    if (process.env.HIH_REPORT_BENCHMARK === '1') {
        const manager = await browser.newPage({ baseURL: info.project.use.baseURL, ignoreHTTPSErrors: true });
        try {
            await signInManager(manager);
            await require('./report-benchmark.cjs')(manager.request, submitVerifiedBooking);
        } finally {
            await manager.close();
        }
    } else {
        await submitVerifiedBooking();
    }
    await expect(page.locator('.receipt-state')).toHaveText('Pending');
    const reference = await page.locator('.booking-reference').innerText();
    expect(reference).toMatch(/^HIH-[A-F0-9]{10}$/);

    const staffContext = await browser.newContext({ ...info.project.use, baseURL: info.project.use.baseURL, ignoreHTTPSErrors: true });
    try {
        const staff = await staffContext.newPage();
        await signInManager(staff);
        await staff.goto('/staff/review-queue');
        await staff.getByRole('link', { name: 'Open booking ' + reference + ' for Browser Guest' }).click();
        await expect(staff.locator('.review-reference')).toContainText(reference);
        await staff.locator('summary').filter({ hasText: 'Approve booking' }).click();
        await staff.getByRole('button', { name: 'Confirm approve booking' }).click();
        await expect(staff.locator('.review-reference [data-status]')).toHaveText('Confirmed');
    } finally {
        await staffContext.close();
    }
    await page.reload();
    await expect(page.getByRole('heading', { name: 'Your reservation' })).toBeVisible();
    await expect(page.locator('.booking-reference')).toHaveText(reference);
    await expect(page.locator('.receipt-state')).toHaveText('Confirmed');
    await page.getByRole('link', { name: 'View reservation status' }).click();
    await page.getByRole('link', { name: 'Request schedule change' }).click();
    await expect(page.locator('.account-reservation')).toContainText(reference);
    await page.getByRole('button', { name: 'Submit change request' }).click();
    await expect(page.locator('[data-change-error]')).toContainText('Choose a different');
    await page.locator('#calendar-days button:enabled:not(.selected)').last().click();
    await page.getByRole('tab', { name: 'Afternoon' }).click();
    await page.locator('#time-slots [data-minute="840"]').click();
    await page.getByRole('button', { name: 'Submit change request' }).press('Enter');
    const confirmation = page.getByRole('dialog', { name: 'Submit change request?' });
    await expect(confirmation).toBeVisible();
    await confirmation.getByRole('button', { name: 'Submit change request' }).click();
    await expect(page.getByRole('heading', { name: 'Schedule change · Pending' })).toBeVisible();
});
