(() => {
    const page = document.querySelector('[data-services-page]');
    if (!page) return;
    const catalog = page.querySelector('[data-services-catalog]');
    const status = page.querySelector('[data-services-status]');
    catalog.addEventListener('click', event => {
        const button = event.target.closest('[data-gallery-direction]');
        if (!button) return;
        const track = button.closest('[data-service-gallery]').querySelector('.service-gallery-track');
        track.scrollBy({ left: track.clientWidth * Number(button.dataset.galleryDirection),
            behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth' });
    });
    if (window.gsap) gsap.matchMedia().add('(prefers-reduced-motion: no-preference)', () => {
        const heading = page.querySelector('h1');
        const words = heading.querySelectorAll('.split-word');
        const intro = gsap.from(words.length ? words : heading, { yPercent: 110, duration: .65,
            stagger: .045, ease: 'power3.out', paused: true });
        window.afterPageArrival(() => { if (intro.parent) intro.play(); });
    });

    function mountRows() {
        if (!window.gsap || !window.ScrollTrigger) return;
        const media = gsap.matchMedia();
        media.add('(prefers-reduced-motion: no-preference)', () => {
            for (const row of catalog.querySelectorAll('.service-entry')) {
                const timeline = gsap.timeline({ paused: true, defaults: { ease: 'power3.out' } })
                    .from(row.querySelector('.service-gallery'), { clipPath: 'inset(8% 0 0 0)', opacity: .35, duration: .55 })
                    .from(row.querySelector('.service-entry-copy').children, { y: 14, opacity: 0, stagger: .045, duration: .42 }, .08);
                ScrollTrigger.create({ trigger: row, start: 'top 92%', once: true,
                    onEnter: () => window.afterPageArrival(() => { if (timeline.parent) timeline.play(); }) });
            }
        });
        return () => media.revert();
    }
    let refreshing = false;
    let lastHtml = null;
    let disposeButtons = () => {};
    let disposeMotion = mountRows();
    async function refresh() {
        if (document.hidden || refreshing || catalog.contains(document.activeElement)) return;
        refreshing = true;
        const controller = new AbortController();
        const timeout = setTimeout(() => controller.abort(), 10000);
        try {
            const response = await fetch(page.dataset.refreshUrl, { cache: 'no-store', signal: controller.signal });
            if (!response.ok) throw new Error('Catalog unavailable');
            const html = await response.text();
            if (document.hidden || catalog.contains(document.activeElement)) return;
            if (lastHtml !== html) {
                disposeButtons();
                disposeMotion?.();
                catalog.innerHTML = html;
                lastHtml = html;
                disposeButtons = window.HoleInHubButtons?.mount(catalog) || (() => {});
                disposeMotion = mountRows();
                window.ScrollTrigger?.refresh();
            }
            status.textContent = '';
        } catch {
            status.textContent = 'We couldn’t refresh services. Please check rates with the venue; we’ll try again shortly.';
        } finally {
            clearTimeout(timeout);
            refreshing = false;
        }
    }
    setInterval(refresh, 45000);
    document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(); });
})();
