(() => {
    const gallery = document.querySelector('[data-gallery]');
    if (!gallery) return;
    const dialog = gallery.querySelector('dialog');
    const panel = dialog.querySelector('.gallery-story-scroll');
    const media = dialog.querySelector('.gallery-story-media');
    const image = media.querySelector('img');
    const video = media.querySelector('video');
    const morph = dialog.querySelector('.gallery-story-morph');
    const copy = dialog.querySelector('.gallery-story-copy');
    const closeButton = dialog.querySelector('.gallery-story-close');
    const filters = gallery.querySelector('.gallery-filters');
    const sections = gallery.querySelectorAll('[data-gallery-category]');
    const cards = [...gallery.querySelectorAll('[data-gallery-story]')]
        .sort((first, second) => Number(first.dataset.contentOrder) - Number(second.dataset.contentOrder));
    const categoryGrids = [...gallery.querySelectorAll('[data-gallery-category] .gallery-masonry')]
        .map(grid => ({ grid, cards: [...grid.children] }));
    const allGrid = document.createElement('div');
    allGrid.className = 'gallery-group gallery-masonry gallery-all';
    filters.after(allGrid);

    function showCategory(category) {
        const showAll = category === 'All';
        allGrid.hidden = !showAll;
        sections.forEach(section => {
            section.hidden = showAll || section.dataset.galleryCategory !== category;
        });
        if (showAll) allGrid.append(...cards);
        else categoryGrids.forEach(({ grid, cards }) => grid.append(...cards));
    }

    showCategory('All');
    const preference = window.matchMedia('(prefers-reduced-motion: reduce)');
    if (window.gsap && window.IntersectionObserver) {
        const seen = new WeakSet();
        gsap.matchMedia().add('(prefers-reduced-motion: no-preference)', context => {
            const pending = [...cards].filter(card => !seen.has(card));
            const frameOf = card => card.querySelector('.gallery-frame');
            const words = gallery.querySelectorAll('.gallery-heading .split-word');
            gsap.set(pending.map(frameOf), { clipPath: 'inset(100% 0% 0% 0%)' });
            const heading = gsap.fromTo(words, { yPercent: 110 }, {
                yPercent: 0, duration: .7, ease: 'power3.out', paused: true,
            });
            context.add('reveal', frames => gsap.to(frames, {
                clipPath: 'inset(0% 0% 0% 0%)', duration: .38, stagger: .035,
                ease: 'power1.in', clearProps: 'clipPath',
            }));
            const observer = new IntersectionObserver(entries => {
                const frames = [];
                for (const entry of entries) {
                    if (!entry.isIntersecting) continue;
                    observer.unobserve(entry.target);
                    seen.add(entry.target);
                    frames.push(frameOf(entry.target));
                }
                if (frames.length) context.reveal(frames);
            });
            let active = true;
            window.afterPageArrival(() => {
                if (!active) return;
                heading.play();
                pending.forEach(card => observer.observe(card));
            });
            return () => {
                active = false;
                observer.disconnect();
            };
        });
    }
    let opener, timeline, closing = false;
    const bounds = element => {
        const { top, left, width, height } = element.getBoundingClientRect();
        return { top, left, width, height };
    };

    function fitMasonryCard(card) {
        const height = card.getBoundingClientRect().height;
        if (height) {
            const gap = parseFloat(getComputedStyle(card).marginBottom);
            // Each implicit grid row is one pixel, including the space below the card.
            card.style.gridRowEnd = `span ${Math.ceil(height + gap)}`;
        }
    }

    if (window.ResizeObserver) {
        gallery.querySelectorAll('.gallery-masonry').forEach(grid => grid.classList.add('is-packed'));
        const observer = new ResizeObserver(entries => entries.forEach(({ target }) => fitMasonryCard(target)));
        cards.forEach(card => {
            fitMasonryCard(card);
            observer.observe(card);
        });
    }

    filters.hidden = false;
    const tabs = [...filters.querySelectorAll('[data-gallery-filter]')];
    let hoveredTab;

    function positionIndicator() {
        const tab = hoveredTab ?? filters.querySelector('[aria-pressed="true"]');
        const { left, width } = tab.getBoundingClientRect();
        const x = left - filters.getBoundingClientRect().left + filters.scrollLeft;
        filters.style.setProperty('--gallery-indicator-x', `${x}px`);
        filters.style.setProperty('--gallery-indicator-width', `${width}px`);
    }

    filters.addEventListener('pointerover', event => {
        if (event.pointerType === 'touch') return;
        hoveredTab = event.target.closest('[data-gallery-filter]');
        positionIndicator();
    });
    filters.addEventListener('pointerleave', () => {
        hoveredTab = null;
        positionIndicator();
    });
    filters.addEventListener('scroll', () => {
        filters.style.setProperty('--gallery-filters-scroll', `${filters.scrollLeft}px`);
    }, { passive: true });
    if (window.ResizeObserver) {
        const indicatorObserver = new ResizeObserver(positionIndicator);
        [filters, ...tabs].forEach(tab => indicatorObserver.observe(tab));
    }
    positionIndicator();

    filters.addEventListener('click', event => {
        const filter = event.target.closest('[data-gallery-filter]');
        if (!filter) return;
        const category = filter.dataset.galleryFilter;
        if (filter.getAttribute('aria-pressed') === 'true') return;
        showCategory(category);
        filters.querySelector('[aria-pressed="true"]').setAttribute('aria-pressed', 'false');
        filter.setAttribute('aria-pressed', 'true');
        positionIndicator();
        if (window.ResizeObserver) cards.forEach(fitMasonryCard);
        window.ScrollTrigger?.refresh();


    });

    gallery.addEventListener('click', event => {
        const card = event.target.closest('[data-gallery-story]');
        if (!card || event.button || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        opener = card;
        const title = card.querySelector('strong').textContent;
        const clip = card.dataset.video;
        const source = card.querySelector('.gallery-frame');
        const hasImage = card.dataset.noImage !== "true";
        const origin = source ? bounds(source) : null;
        dialog.querySelector('h2').textContent = title;
        copy.querySelector('.gallery-category').textContent = card.dataset.category;
        copy.querySelector('.gallery-story-summary').textContent = card.dataset.summary;
        if (hasImage) image.src = card.href;
        else image.removeAttribute("src");
        image.alt = title;
        image.hidden = !hasImage || Boolean(clip);
        media.hidden = !hasImage && !clip;
        video.hidden = !clip;
        if (clip) {
            video.src = '/media/facebook/' + clip;
            if (hasImage) video.poster = card.href;
            else video.removeAttribute("poster");
            video.setAttribute('aria-label', title);
        }
        dialog.showModal();
        panel.scrollTop = 0;
        window.ScrollSmoother?.get()?.paused(true, true);
        if (origin && window.gsap && !preference.matches) {
            morph.src = card.href;
            morph.hidden = false;
            timeline = gsap.timeline({
                onComplete: () => { morph.hidden = true; },
                onReverseComplete: () => dialog.close(),
            })
                .set(media, { opacity: 0 }, 0)
                .fromTo(morph, { ...origin, opacity: 1 }, { ...bounds(media), opacity: 1, duration: .52, ease: 'power3.inOut' }, 0)
                .set(media, { opacity: 1 }, .52)
                .fromTo(panel, { opacity: 0 }, { opacity: 1, duration: .28, ease: 'power2.out' }, .26)
                .fromTo(copy, { opacity: 0, y: 22 }, { opacity: 1, y: 0, duration: .38, ease: 'power2.out' }, .30)
                .fromTo(closeButton, { opacity: 0, scale: .75 }, { opacity: 1, scale: 1, duration: .28, ease: 'back.out(1.5)' }, .36);
        }
        if (clip && !preference.matches) video.play().catch(() => {});
    });

    function close() {
        if (closing) return;
        closing = true;
        video.pause();
        if (timeline && !preference.matches && !panel.scrollTop) {
            morph.hidden = false;
            timeline.timeScale(1.35).reverse();
        } else {
            dialog.close();
        }
    }

    closeButton.addEventListener('click', close);
    dialog.addEventListener('click', event => { if (event.target === dialog) close(); });
    dialog.addEventListener('cancel', event => { event.preventDefault(); close(); });
    dialog.addEventListener('close', () => {
        timeline?.revert();
        timeline = null;
        morph.hidden = true;
        closing = false;
        if (video.hasAttribute('src')) {
            video.removeAttribute('src');
            video.load();
        }
        window.ScrollSmoother?.get()?.paused(Boolean(document.querySelector('dialog:modal, #site-menu[open]')));
        opener?.focus({ preventScroll: true });
    });
    preference.addEventListener('change', () => {
        if (!preference.matches || !dialog.open) return;
        if (closing) { dialog.close(); return; }
        timeline?.revert();
        timeline = null;
        morph.hidden = true;
        video.pause();
    });
})();
