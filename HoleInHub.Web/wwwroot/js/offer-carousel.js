const track = document.getElementById('home-offers');
if (track) mountCarousel(track);

function mountCarousel(track) {
    const section = track.closest('.venue-promotions');
    const controls = section.querySelector('[data-offer-controls]');
    const previous = controls.querySelector('[data-offer-previous]');
    const next = controls.querySelector('[data-offer-next]');
    const status = section.querySelector('[data-offer-status]');
    const slides = [...track.children];
    const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
    let step = 0;
    let target;
    let drag;
    let suppressClick = false;
    let settledIndex = 0;
    let settleTimer;

    const end = () => track.scrollWidth - track.clientWidth;
    const currentIndex = () => step ? Math.round(track.scrollLeft / step) : 0;

    function updateControls() {
        const position = target ?? track.scrollLeft;
        previous.setAttribute('aria-disabled', position <= 1);
        next.setAttribute('aria-disabled', position >= end() - 1);
    }

    function measure() {
        target = undefined;
        step = slides.length > 1 ? slides[1].getBoundingClientRect().left - slides[0].getBoundingClientRect().left : 0;
        if (end() <= 1 && controls.contains(document.activeElement)) track.focus({ preventScroll: true });
        controls.hidden = end() <= 1;
        updateControls();
    }

    function settle() {
        if (drag?.active) return;
        target = undefined;
        updateControls();
        const index = currentIndex();
        if (index === settledIndex) return;
        settledIndex = index;
        const slide = slides[index];
        if (slide) status.textContent = `${slide.querySelector('h3').textContent.trim()} (${slide.getAttribute('aria-label')})`;
    }

    function goTo(position) {
        const destination = Math.max(0, Math.min(end(), position));
        if (Math.abs(destination - track.scrollLeft) < 1 && target === undefined) return;
        target = destination;
        track.scrollTo({ left: destination, behavior: reducedMotion.matches ? 'instant' : 'smooth' });
        updateControls();
    }

    for (const [button, direction] of [[previous, -1], [next, 1]]) {
        button.addEventListener('click', () => {
            if (button.getAttribute('aria-disabled') === 'true') return;
            const index = target === undefined ? currentIndex() : Math.round(target / step);
            goTo((index + direction) * step);
        });
    }

    track.addEventListener('scroll', updateControls, { passive: true });
    if ('onscrollend' in track) {
        track.addEventListener('scrollend', settle);
    } else {
        track.addEventListener('scroll', () => {
            clearTimeout(settleTimer);
            settleTimer = setTimeout(settle, 120);
        }, { passive: true });
    }

    track.addEventListener('pointerdown', event => {
        suppressClick = false;
        if (event.target.closest('dialog')) return;
        target = undefined;
        updateControls();
        if (event.pointerType !== 'mouse' || event.button !== 0 || end() <= 1) return;
        drag = { pointerId: event.pointerId, x: event.clientX, active: false };
    });

    track.addEventListener('pointermove', event => {
        if (drag?.pointerId !== event.pointerId) return;
        const distance = event.clientX - drag.x;
        if (!drag.active) {
            if (Math.abs(distance) < 6) return;
            drag.active = true;
            drag.left = track.scrollLeft;
            track.classList.add('is-dragging');
            track.setPointerCapture(event.pointerId);
        }
        event.preventDefault();
        track.scrollLeft = drag.left - distance;
    });

    function finishDrag(event) {
        if (drag?.pointerId !== event.pointerId) return;
        const { active } = drag;
        drag = undefined;
        if (!active) return;
        suppressClick = event.type === 'pointerup';
        const index = currentIndex();
        track.classList.remove('is-dragging');
        goTo(index * step);
    }

    track.addEventListener('pointerup', finishDrag);
    track.addEventListener('pointercancel', finishDrag);
    track.addEventListener('lostpointercapture', finishDrag);
    track.addEventListener('pointerleave', event => {
        if (!drag?.active) finishDrag(event);
    });
    track.addEventListener('dragstart', event => {
        if (drag && event.target.closest('img, a')) event.preventDefault();
    });
    track.addEventListener('click', event => {
        if (!suppressClick || event.detail === 0) return;
        suppressClick = false;
        event.preventDefault();
        event.stopPropagation();
    }, true);

    track.dataset.ready = '';
    measure();
    new ResizeObserver(measure).observe(track);
}
