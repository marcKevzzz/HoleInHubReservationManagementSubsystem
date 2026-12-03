const { test, expect } = require('@playwright/test');
const { readFile } = require('node:fs/promises');
const { tmpdir } = require('node:os');
const { join } = require('node:path');
const { signInManager } = require('./fixture.cjs');

test('public menu and footer fit the viewport', async ({ page, isMobile }) => {
    await page.emulateMedia({ reducedMotion: 'reduce' });
    if (isMobile) await page.setViewportSize({ width: 335, height: 560 });
    await page.goto('/Home/Contacts');

    const menu = page.locator('#site-menu');
    const toggle = menu.locator('summary');
    await toggle.click();
    const menuLanguage = menu.locator('.menu-language .customer-language');
    const headerLanguage = page.locator('.header-language');
    if (isMobile) {
        await expect(menu.locator('.menu-bottom')).toBeHidden();
        await expect(headerLanguage).toBeHidden();
        await expect(menuLanguage).toBeVisible();
        const [socials, language] = await Promise.all([
            menu.locator('.social-links').boundingBox(), menuLanguage.boundingBox()
        ]);
        expect(language.y).toBeGreaterThanOrEqual(socials.y + socials.height);
        const korean = menuLanguage.getByRole('button', { name: '한국어' });
        await expect(korean).toHaveCSS('font-size', '12px');
        const target = await korean.boundingBox();
        expect(target.width).toBeGreaterThanOrEqual(44);
        expect(target.height).toBeGreaterThanOrEqual(44);
        await korean.tap();
        await expect(page.locator('html')).toHaveAttribute('lang', 'ko');
    } else {
        await expect(menu.locator('.menu-bottom')).toBeVisible();
        await expect(headerLanguage).toBeVisible();
        await expect(menuLanguage).toBeHidden();
        await toggle.press('Escape');
    }
    await expect(menu).not.toHaveAttribute('open', '');

    const footer = page.locator('.venue-footer');
    await expect(footer.locator('.customer-language')).toHaveCount(0);
    const logo = footer.locator('.footer-signature img');
    await logo.scrollIntoViewIfNeeded();
    await logo.evaluate(img => img.decode());
    const [image, frame, copyright, bounds] = await Promise.all([
        logo.boundingBox(), footer.locator('.footer-signature').boundingBox(),
        footer.locator('small').boundingBox(), footer.boundingBox()
    ]);
    expect(image.x).toBeGreaterThan(bounds.x);
    expect(image.x + image.width).toBeLessThan(bounds.x + bounds.width);
    if (isMobile) {
        expect(image.y).toBeGreaterThanOrEqual(frame.y);
        expect(image.y + image.height).toBeLessThanOrEqual(frame.y + frame.height + 1);
        expect(copyright.y).toBeGreaterThan(image.y + image.height);
    } else {
        expect(frame.width).toBeGreaterThan(bounds.width * 0.8);
        expect(image.y).toBeLessThan(frame.y);
        expect(copyright.y + copyright.height).toBeLessThanOrEqual(frame.y);
    }
    await expect(footer.locator('.footer-meta')).toHaveCSS('border-top-width', '0px');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true);
});

test.describe('phone layout', () => {
    test.use({ reducedMotion: 'reduce' });
    test.beforeEach(({ isMobile }) => test.skip(!isMobile, 'Phone viewport regression'));

    test('Korean navigation and the booking calendar fit a narrow phone', async ({ page }) => {
        await page.setViewportSize({ width: 360, height: 560 });
        await page.goto('/Home/Services');
        const menu = page.locator('#site-menu summary');
        await menu.tap();
        await expect(page.locator('[data-cookie-popout]')).toBeHidden();
        await page.locator('#site-menu button[lang=ko]').tap();
        await expect(page.locator('html')).toHaveAttribute('lang', 'ko');
        await expect(page.locator('#site-menu')).not.toHaveAttribute('open', '');
        await expect(page.locator('.header-actions .profile-link')).toBeVisible();

        await page.goto('/Reservations/Create');
        await page.locator('#booking-browse').tap();
        const cookieAccept = page.locator('[data-cookie-accept]');
        if (await cookieAccept.isVisible()) await cookieAccept.tap();
        await page.locator('#step-next').tap();
        await page.locator('#next-month').tap();
        const day = page.locator('#calendar-days button:enabled').first();
        await expect(day).toBeVisible();
        expect((await day.boundingBox()).height).toBeGreaterThanOrEqual(44);
        await day.tap();
        const slot = page.locator('#time-slots button:enabled').first();
        await expect(slot).toBeVisible();
        expect((await slot.boundingBox()).height).toBeGreaterThanOrEqual(44);
        await slot.tap();
        await expect(slot).toHaveAttribute('aria-pressed', 'true');
        expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
    });

    test('account navigation stays inside the viewport across phone widths', async ({ page }) => {
        const directory = join(tmpdir(), 'hih-browser-' + process.env.HIH_BROWSER_RUN_ID);
        const customer = JSON.parse(await readFile(join(directory, 'consent.json'), 'utf8'));
        await page.goto('/my-profile');
        await page.getByLabel('Email', { exact: true }).fill(customer.Email);
        await page.getByLabel('Password', { exact: true }).fill(customer.password);
        await page.getByRole('button', { name: 'Sign in', exact: true }).tap();
        await expect(page).toHaveURL(/\/my-profile$/);

        for (const width of [360, 375, 390, 414, 430]) {
            await page.setViewportSize({ width, height: 720 });
            const navigation = page.locator('.account-navigation');
            await expect(navigation).toBeVisible();
            const bounds = await navigation.boundingBox();
            expect(bounds.x).toBeGreaterThanOrEqual(0);
            expect(bounds.x + bounds.width).toBeLessThanOrEqual(width);
            expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(width);
        }
    });

    test('report charts and settings help stay within a resized phone viewport', async ({ page }) => {
        await page.setViewportSize({ width: 430, height: 680 });
        await signInManager(page);
        await page.goto('/manager/reports');
        await expect(page.locator('.reports-page canvas').first()).toBeVisible();
        await page.setViewportSize({ width: 360, height: 680 });
        expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);

        await page.goto('/staff/settings');
        await page.getByRole('button', { name: 'About reservation rules' }).focus();
        const tooltip = page.locator('#rules-help');
        await expect(tooltip).toBeVisible();
        const bounds = await tooltip.boundingBox();
        expect(bounds.x).toBeGreaterThanOrEqual(0);
        expect(bounds.x + bounds.width).toBeLessThanOrEqual(360);
        expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
    });
});
