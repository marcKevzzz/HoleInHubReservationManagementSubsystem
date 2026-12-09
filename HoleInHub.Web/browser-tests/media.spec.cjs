const {test,expect}=require('@playwright/test');
const {signInManager}=require('./fixture.cjs');
test('lightbox plays and stops videos and shows thumbnail previews',async({page})=>{
 await page.goto('/reservations/create');
 await page.locator('#booking-browse').click();
 // Exercise the gallery independently of the wizard's current step.
 const open=()=>page.locator('[data-resource="bay-2"] [data-booking-media]').evaluate(link=>link.click());
 await open();
 const dialog=page.locator('#booking-media-dialog'),video=dialog.locator('[data-media-stage] video');
 await expect(dialog).toBeVisible();
 expect(await video.evaluate(v=>v.paused && v.controls)).toBe(true);
 const play=()=>video.evaluate(v=>{ void v.play().catch(()=>{}); });
 await play();
 await expect.poll(()=>video.evaluate(v=>!v.paused && v.muted && v.currentTime>0)).toBe(true);
 const previews=dialog.locator('.media-thumbnails img');await expect(previews).toHaveCount(2);
 await expect.poll(()=>previews.evaluateAll(images=>images.every(img=>img.complete && img.naturalWidth>0))).toBe(true);
 const previous=await video.elementHandle();await dialog.locator('[data-media-next]').click();
 await expect(video).toHaveAttribute('src','/media/bays/bays-1-2-3-b.mp4');
 await play();
 await expect.poll(()=>video.evaluate(v=>!v.paused && v.currentTime>0)).toBe(true);
 expect(await previous.evaluate(v=>v.paused)).toBe(true);
 const current=await video.elementHandle();await dialog.locator('[data-media-close]').click();
 await expect(dialog).not.toBeVisible();expect(await current.evaluate(v=>v.paused)).toBe(true);
 await page.emulateMedia({reducedMotion:'reduce'});await open();
 await dialog.locator('.media-thumbnails button').last().click();
 await expect(video).toHaveAttribute('src','/media/bays/bays-1-2-3-b.mp4');
 expect(await video.evaluate(v=>v.paused)).toBe(true);
});

for (const [kind, editorUrl, indexUrl] of [
    ['service', '/admin/services/Regular/edit', '/admin/services'],
    ['bay', '/admin/resources/bay/bay-2', '/admin/resources']
]) {
    test(`${kind} media survives save and plays in the editor lightbox`, async ({ page, request }) => {
        await signInManager(page);
        await page.goto(editorUrl);
        const gallery = page.locator('[data-service-gallery]');
        const viewer = page.getByRole('dialog', { name: 'Media preview' });
        await expect(page.getByText('Booking videos', { exact: true })).toHaveCount(0);
        if (kind === 'bay') {
            const clips = gallery.getByRole('button', { name: /^Play Bays 1/ });
            await expect(clips).toHaveCount(2);
            const first = await clips.first().boundingBox();
            const second = await clips.last().boundingBox();
            expect(first.width).toBeGreaterThan(second.width);
            expect(first.height).toBeGreaterThan(second.height);
            await clips.first().click();
            await expect(viewer.locator('figcaption')).toHaveText('bays-1-2-3-a.mp4');
            await viewer.getByRole('button', { name: 'Close preview' }).click();
            await expect(viewer).toBeHidden();
        }
        const mediaPath = name => require('node:path').join(__dirname, '../wwwroot/media/bays', name);
        await gallery.locator('input[type="file"]').setInputFiles([mediaPath('vip-a.webp'), mediaPath('vip-a.mp4')]);
        const save = page.getByRole('button', { name: `Save ${kind}`, exact: true });
        await save.click();
        await expect(page).toHaveURL(new URL(indexUrl, page.url()).href);
        await page.goto(editorUrl);

        const upload = gallery.getByRole('button', { name: /^Play gallery video/ });
        if (kind === 'bay') {
            await expect(gallery.getByRole('button', { name: /^Play Bays 1/ })).toHaveCount(2);
            await expect(page.locator('#booking-cover-clip')).toHaveValue('bays-1-2-3-a');
        }
        await expect(gallery.locator('figcaption')).toHaveCount(0);
        await gallery.getByRole('button', { name: /^Enlarge image/ }).last().click();
        await expect(viewer.locator('figcaption')).toHaveText('vip-a.webp');
        await viewer.getByRole('button', { name: 'Close preview' }).click();
        await expect(viewer).toBeHidden();
        await upload.click();
        const video = viewer.locator('video');
        await expect(video).toBeVisible();
        await expect(viewer.locator('figcaption')).toHaveText('vip-a.mp4');
        expect(await video.evaluate(player => player.controls)).toBe(true);
        const response = await request.get(await video.getAttribute('src'), { headers: { Range: 'bytes=0-31' } });
        expect(response.status()).toBe(206);
        expect(response.headers()['content-type']).toBe('video/mp4');
        const player = await video.elementHandle();
        await player.evaluate(element => { element.muted = true; return element.play(); });
        await expect.poll(() => player.evaluate(element => element.currentTime)).toBeGreaterThan(0);
        await viewer.getByRole('button', { name: 'Close preview' }).click();
        await expect(viewer).toBeHidden();
        expect(await player.evaluate(element => element.paused)).toBe(true);
        await upload.click();
        await expect(viewer).toBeVisible();
        await page.mouse.click(4, 4);
        await expect(viewer).toBeHidden();
    });
}
