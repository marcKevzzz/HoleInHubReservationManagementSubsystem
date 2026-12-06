(() => {
    const form = document.querySelector('[data-staff-pin]');
    if (!form) return;

    const boxes = form.querySelector('[data-code-slots]');
    const input = form.querySelector('#Pin');
    const error = form.querySelector('[data-pin-error]');
    const button = form.querySelector('button[type="submit"]');
    const pause = form.querySelector('[data-sign-in-pause]');
    let submitting = false;

    input.addEventListener('input', () => {
        error.hidden = true;
        if (input.value.length === input.maxLength && !submitting && !button.disabled) form.requestSubmit();
    });

    form.addEventListener('submit', event => {
        if (submitting) {
            event.preventDefault();
            return;
        }
        submitting = true;
        input.readOnly = true;
        button.disabled = true;
        window.HoleInHubButtons?.setLabel(button, 'Signing in…');
        form.setAttribute('aria-busy', 'true');
    });

    window.addEventListener('pageshow', event => {
        if (!event.persisted) return;
        submitting = false;
        input.value = '';
        input.readOnly = false;
        button.disabled = Boolean(pause && !pause.hidden);
        window.HoleInHubButtons?.setLabel(button, 'Sign in');
        form.setAttribute('aria-busy', 'false');
        input.dispatchEvent(new Event('input', { bubbles: true }));
    });

    if (input.getAttribute('aria-invalid') === 'true') {
        input.focus({ preventScroll: true });
        if (!window.matchMedia('(prefers-reduced-motion: reduce)').matches) {
            window.gsap?.to(boxes, { keyframes: { x: [0, -7, 7, -4, 4, 0] }, duration: 0.32, ease: 'power2.out' });
        }
    }
})();
