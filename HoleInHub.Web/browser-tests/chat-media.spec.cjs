const { test, expect } = require('@playwright/test');

test.use({ reducedMotion: 'reduce', locale: 'en-PH' });

async function expectMediaOverlay(viewer, media) {
    const title = viewer.getByRole('heading');
    const close = viewer.getByRole('button', { name: 'Close', exact: true });
    await expect(close.locator('svg')).toBeVisible();
    await expect(title).toHaveCSS('white-space', 'nowrap');
    await expect(title).toHaveCSS('text-overflow', 'ellipsis');
    const [mediaBox, closeBox, titleBox] = await Promise.all([media.boundingBox(), close.boundingBox(), title.boundingBox()]);
    expect(closeBox.y).toBeGreaterThanOrEqual(mediaBox.y);
    expect(closeBox.y + closeBox.height).toBeLessThan(mediaBox.y + mediaBox.height);
    expect(closeBox.x + closeBox.width).toBeLessThanOrEqual(mediaBox.x + mediaBox.width);
    expect(titleBox.x + titleBox.width).toBeLessThanOrEqual(closeBox.x);
}

test('chat answers open real photos and videos in a lightbox', async ({ page }) => {
    await page.goto('/Home/About');
    await page.getByLabel('Ask the Hub', { exact: true }).click();
    const input = page.getByRole('textbox', { name: 'Your question' });
    await input.fill('How does the simulator work? Show me a video.');
    await input.press('Enter');

    const chat = page.locator('#venue-chat');
    const conversation = chat.getByRole('log');
    await expect(conversation).toContainText('shows where it lands on a virtual course');
    const photo = conversation.getByRole('link', { name: 'See the simulator bays' });
    const clip = conversation.getByRole('link', { name: 'Tour a Regular bay' });
    const viewer = page.getByRole('dialog');
    await photo.focus();
    await photo.press('Enter');
    await expect(viewer).toHaveAccessibleName('See the simulator bays');
    const image = viewer.getByRole('img', { name: 'Indoor golf simulator bays at Hole In Hub' });
    await expect.poll(() => image.evaluate(img => img.naturalWidth)).toBeGreaterThan(0);
    await expectMediaOverlay(viewer, image);
    const title = viewer.getByRole('heading');
    await title.evaluate(heading => { heading.textContent = heading.textContent.repeat(10); });
    expect(await title.evaluate(heading => heading.scrollWidth > heading.clientWidth)).toBe(true);
    await page.keyboard.press('Escape');
    await expect(viewer).toBeHidden();
    await expect(photo).toBeFocused();
    await expect(chat).toHaveAttribute('open', '');

    await clip.click();
    await expect(viewer).toHaveAccessibleName('Tour a Regular bay');
    const video = viewer.locator('video');
    await expect(video).toHaveAttribute('controls', '');
    expect(await video.evaluate(player => player.paused)).toBe(true);
    await video.evaluate(player => { player.muted = true; return player.play(); });
    await expect.poll(() => video.evaluate(player => player.currentTime), { timeout: 15_000 }).toBeGreaterThan(0);
    await expectMediaOverlay(viewer, video);
    await viewer.getByRole('button', { name: 'Close', exact: true }).click();
    await expect(video).toHaveCount(0);
    await expect(clip).toBeFocused();

    await chat.getByRole('button', { name: 'First visit' }).click();
    await expect(conversation).toContainText('learn grip and setup');
    await expect(conversation.getByRole('link', { name: 'See a coaching session' })).toBeVisible();
    await expect(chat.locator('[data-options] button')).toHaveText(['Clubs and equipment', 'Coaching and classes']);
});

test('common topics are ordered and contact details stay inside the chat reply', async ({ page }) => {
    await page.goto('/Home/Contacts');
    const venue = page.locator('.venue-contact');
    const address = await venue.locator('address').innerText();
    const facebook = await venue.locator('[data-chat-contact="facebook"]').getAttribute('href');
    const maps = await venue.locator('[data-chat-contact="location"]').getAttribute('href');
    await page.getByLabel('Ask the Hub', { exact: true }).click();
    const chat = page.locator('#venue-chat');
    const suggestions = chat.locator('[data-options] button');
    await expect(suggestions).toHaveText(['Rates', 'Check dates', 'Location & hours', 'Contacts', 'How does the simulator work?']);

    const answer = chat.getByRole('log').locator('.chat-answer').last();
    await chat.getByRole('button', { name: 'Contacts', exact: true }).click();
    await expect(answer.getByRole('link', { name: address, exact: true })).toHaveAttribute('href', maps);
    for (const name of ['Facebook', 'Instagram', 'TikTok', 'Grab']) {
        await expect(answer.getByRole('link', { name, exact: true })).toBeVisible();
    }
    await expect(answer.locator('a[href^="tel:"]')).toBeVisible();
    await expect(answer.locator('a[href^="mailto:"]')).toBeVisible();
    await expect(suggestions).toHaveCount(0);

    const input = chat.getByRole('textbox', { name: 'Your question' });
    await input.fill('whats ther fb');
    await input.press('Enter');
    await expect(answer.getByRole('link', { name: 'Facebook', exact: true })).toHaveAttribute('href', facebook);
    await expect(answer.getByRole('link')).toHaveCount(1);

    await input.fill('whats their locations');
    await input.press('Enter');
    await expect(answer.getByRole('link', { name: address, exact: true })).toHaveAttribute('href', maps);
    await expect(answer).toContainText('Monday');
    await expect(suggestions).toHaveCount(0);
});
