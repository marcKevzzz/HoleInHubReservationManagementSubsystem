(() => {
    const content = document.querySelector('.account-inner, .booking-verification-page');
    const form = content?.querySelector('form');
    if (!form || form.hasAttribute?.('data-email-code') || form.hasAttribute?.('data-staff-pin')) return;

    // Only the form moves; the shared photo stays still between account pages.
    function enter() {
        window.HoleInHubMotion?.enter(content);
    }
    enter();
    window.addEventListener('pageshow', event => { if (event.persisted) enter(); });


    content.querySelectorAll('.auth-switch a,.auth-recovery').forEach(link => link.classList.add('prototype-link'));
    const inputs = [...form.querySelectorAll('input:not([type="hidden"]):not([type="checkbox"]), #PoliciesAccepted')];
    content.querySelectorAll('[data-password-toggle]').forEach(toggle => {
        const input = document.getElementById(toggle.dataset.passwordToggle);
        const name = input.name === 'ConfirmPassword' ? 'confirm password' : 'password';
        toggle.hidden = false;
        toggle.addEventListener('click', () => {
            const show = input.type === 'password';
            input.type = show ? 'text' : 'password';
            const label = `${show ? 'Hide' : 'Show'} ${name}`;
            toggle.setAttribute('aria-label', window.HoleInHubText?.t(label) ?? label);
            toggle.querySelector('.password-eye').toggleAttribute('hidden', show);
            toggle.querySelector('.password-eye-slash').toggleAttribute('hidden', !show);
        });
    });
    const contact = form.querySelector('[data-signup-contact]');
    const country = contact?.querySelector('select');
    const phone = contact?.querySelector('input');
    const phonePattern = phone && new RegExp('^(?:' + phone.dataset.phonePattern + ')$');
    if (country) {
        if (phone.value && !phone.validity.badInput && /^[0-9+ ()-]+$/.test(phone.value)) {
            const saved = ProfilePhone.saved(phone.value);
            country.value = saved.country;
            phone.value = saved.national;
        }
        country.disabled = false;
        country.hidden = false;
        country.addEventListener('change', () => { if (phone.value) validate(phone); });
        form.addEventListener('formdata', event => {
            event.formData.set(phone.name, ProfilePhone.full(country.value, phone.value));
        });
    }
    const touched = new Set();
    const timers = new Map();
    function validate(input) {
        const feedback = document.getElementById(`${input.id}-error`);
        if (!feedback) return input.checkValidity?.() ?? true;
        let message = '';
        const value = input.value.trim();
        if (input.id === 'PoliciesAccepted') message = input.checked ? '' : input.dataset.requiredMessage;
        else if (input === phone) message = ProfilePhone.error(country.value, value, phonePattern);
        else if (!value) message = ({FirstName:'Enter your first name.',LastName:'Enter your last name.',Birthdate:'Enter your birthdate.'})[input.name] || (input.type === 'email' ? 'Enter your email address.' : 'Enter your password.');
        else if (input.validity.typeMismatch) message = 'Enter a valid email address.';
        else if (input.maxLength > 0 && input.value.length > input.maxLength) message = `Use no more than ${input.maxLength} characters.`;
        else if (['FirstName','LastName'].includes(input.name) && (input.validity.patternMismatch || (value.match(/\p{L}/gu)?.length ?? 0) < 2)) {
            message = "Enter at least two letters. Numbers aren't allowed; spaces, commas, apostrophes, periods and hyphens are allowed.";
        } else if (input.validity.patternMismatch) message = 'Enter a six-digit PIN.';
        else if (input.dataset.passwordRules && input.value.length < 8) {
            message = 'Use 8–128 characters.';
        } else if (input.name === 'ConfirmPassword' && input.value !== form.elements.Password.value) message = 'Passwords do not match.';
        else if (input.name === 'ConfirmPin' && input.value !== form.elements.Pin.value) message = 'PINs do not match.';
        input.setAttribute('aria-invalid', String(Boolean(message)));
        const text = message;
        const next = window.HoleInHubText?.t(text) ?? text;
        if (feedback.textContent !== next) {
            feedback.textContent = next;
            feedback.dataset.valid = String(!message);
            if (next) window.HoleInHubMotion?.enter(feedback, { y: 3, opacity: .65, duration: .18 });
        }
        return !message;
    }
    inputs.forEach(input => {
        if (input.id === 'PoliciesAccepted') {
            input.addEventListener('change', () => validate(input));
            return;
        }
        input.addEventListener('input', () => {
            clearTimeout(timers.get(input));
            timers.set(input, setTimeout(() => { touched.add(input); validate(input); }, 450));
            if (input.name === 'Password') {
                const confirm = form.elements.ConfirmPassword;
                if (confirm && touched.has(confirm)) {
                    clearTimeout(timers.get(confirm));
                    timers.set(confirm, setTimeout(() => validate(confirm), 450));
                }
            }
        });
        input.addEventListener('blur', () => {
            clearTimeout(timers.get(input));
            touched.add(input);
            if (!validate(input)) window.HoleInHubAuthFeedback?.shake(input.closest?.('.field') ?? input);
        });
    });
    // Native validation remains available when this enhancement cannot run.
    form.noValidate = true;
    let submitting=false;
    const submitButtons=[...form.querySelectorAll('button[type="submit"]')];
    window.addEventListener('pageshow', () => {
        submitting = false;
        const locked = Boolean(form.querySelector('[data-sign-in-pause]:not([hidden])'));
        submitButtons.forEach(button => {
            button.disabled = locked;
            button.removeAttribute('aria-busy');
        });
    });
    form.addEventListener('submit', event => {
        if(submitting){event.preventDefault();return;}
        const invalid = inputs.filter(input => {
            clearTimeout(timers.get(input));
            return !validate(input);
        });
        if (invalid.length) { event.preventDefault(); invalid[0].focus(); window.HoleInHubAuthFeedback?.invalid(invalid, 'Check the highlighted fields.'); return; }
        submitting=true;submitButtons.forEach(button=>{button.disabled=true;button.setAttribute("aria-busy","true");});
    });
})();
