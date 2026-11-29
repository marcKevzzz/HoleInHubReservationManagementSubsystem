(() => {
    const filterMenu = document.querySelector('.account-filter-menu');
    if (filterMenu) {
        document.addEventListener('keydown', event => {
            if (event.key === 'Escape' && filterMenu.open) { filterMenu.open = false; filterMenu.querySelector('summary').focus(); }
        });
        document.addEventListener('pointerdown', event => { if (!filterMenu.contains(event.target)) filterMenu.open = false; });
    }
    const accountNav = document.querySelector('.account-navigation');
    const header = document.querySelector('.site-header');
    const fromTab = document.documentElement?.dataset.accountFromTab;
    if (fromTab && accountNav) {
        delete document.documentElement.dataset.accountFromTab;
        const current = accountNav.querySelector('[aria-current="page"]');
        const previous = [...accountNav.querySelectorAll('a')].find(link => link.pathname === fromTab);
        if (previous && current && previous !== current && !window.matchMedia('(prefers-reduced-motion: reduce)').matches) {
            accountNav.style.setProperty('--account-tab-travel', previous.getBoundingClientRect().left - current.getBoundingClientRect().left + 'px');
            current.setAttribute('data-account-tab-arrival', '');
            current.addEventListener('animationend', () => current.removeAttribute('data-account-tab-arrival'), { once: true });
        }
    }
    if (accountNav && header) {
        const offset = () => header.getBoundingClientRect().height;
        const updateOffset = () => accountNav.style.setProperty('--account-header-height', offset() + 'px');
        updateOffset();
        window.addEventListener('resize', updateOffset);
        if (window.ScrollSmoother?.get() && window.ScrollTrigger) {
            accountNav.style.position = 'relative';
            accountNav.style.top = '0';
            window.ScrollTrigger.create({
                trigger: accountNav, start: () => 'top ' + offset(),
                endTrigger: accountNav.closest('.account-hub'), end: () => 'bottom ' + (offset() + accountNav.offsetHeight),
                pin: true, pinReparent: true, pinSpacing: false, invalidateOnRefresh: true,
            });
        }
    }
    if (!window.ResizeObserver) return;
    for (const nav of document.querySelectorAll('.account-navigation, .account-reservation-tabs')) {
        const current = nav.querySelector('a[aria-current="page"]');
        if (!current) continue;

        let hovered;
        function position() {
            const link = nav.classList.contains('account-navigation') ? current : hovered ?? nav.querySelector('a:focus-visible') ?? current;
            const bounds = link.getBoundingClientRect();
            const left = bounds.left - nav.getBoundingClientRect().left + nav.scrollLeft;
            nav.style.setProperty('--account-indicator-x', left + 'px');
            nav.style.setProperty('--account-indicator-width', bounds.width + 'px');
        }
        nav.addEventListener('pointerover', event => {
            if (event.pointerType === 'touch') return;
            hovered = event.target.closest('a');
            position();
        });
        nav.addEventListener('pointerleave', () => { hovered = null; position(); });
        nav.addEventListener('focusin', position);
        nav.addEventListener('focusout', () => requestAnimationFrame(position));
        const resize = new ResizeObserver(position);
        resize.observe(nav);
        nav.querySelectorAll('a').forEach(link => resize.observe(link));
        position();
        nav.setAttribute('data-hover-indicator', '');
    }
})();
