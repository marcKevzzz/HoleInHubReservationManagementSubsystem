(() => {
    const list = document.querySelector('[data-publish-url]');
    const dialog = document.querySelector('[data-publish-dialog]');
    if (!list || !dialog) return;
    const form = list.closest('form');
    const confirm = dialog.querySelector('[data-publish-confirm]');
    let active;
    let busy = false;

    for (const editor of list.querySelectorAll('details')) {
        const toggle = editor.querySelector('[data-policy-publish]');
        if (!toggle) continue;
        toggle.checked = false;
        const field = editor.querySelector('textarea');
        const formatting = editor.querySelector('[data-policy-formatting]');
        const badge = editor.querySelector('[data-policy-badge]');
        const error = editor.querySelector('[data-policy-error]');
        if (formatting) {
            formatting.hidden = false;
            formatting.addEventListener('click', event => {
                const button = event.target.closest('[data-policy-format]');
                if (!button) return;

                let { selectionStart: start, selectionEnd: end, value } = field;
                const marker = button.dataset.policyFormat === 'bold' ? '**' : '*';
                let replacement;
                let cursor;
                if (button.dataset.policyFormat === 'heading') {
                    start = start === 0 ? 0 : value.lastIndexOf('\n', start - 1) + 1;
                    end = start;
                    replacement = '## ';
                    cursor = start + replacement.length;
                    if (value.startsWith(replacement, start)) {
                        field.focus();
                        return;
                    }
                } else {
                    const selected = value.slice(start, end);
                    replacement = selected
                        ? selected.replace(/\S(?:[^\n]*\S)?/g, line => marker + line + marker)
                        : marker + marker;
                    cursor = start + (selected ? replacement.length : marker.length);
                }
                field.focus();
                if (value.length - (end - start) + replacement.length > field.maxLength) return;
                field.setRangeText(replacement, start, end);
                field.setSelectionRange(cursor, cursor);
                field.dispatchEvent(new Event('input', { bubbles: true }));
            });
        }
        let publishedText = badge.textContent === 'Published' ? field.value.trim() : null;
        function updateBadge() {
            badge.textContent = field.value.trim() === publishedText ? 'Published' : 'Draft';
        }
        field.addEventListener('input', () => {
            error.textContent = '';
            field.removeAttribute('aria-invalid');
            updateBadge();
        });
        toggle.addEventListener('change', () => {
            if (!toggle.checked) return;
            if (!field.value.trim() || field.value.length > 12000) {
                toggle.checked = false;
                error.textContent = 'Enter policy text of up to 12,000 characters.';
                field.setAttribute('aria-invalid', 'true');
                field.focus();
                return;
            }
            active = { editor, field, toggle, error, markPublished(text) { publishedText = text; updateBadge(); } };
            dialog.querySelector('[data-publish-title]').textContent = editor.dataset.policyName;
            dialog.showModal();
        });
    }

    dialog.addEventListener('click', event => {
        if (!busy && event.target.closest('[data-publish-cancel]')) dialog.close();
    });
    dialog.addEventListener('cancel', event => { if (busy) event.preventDefault(); });
    dialog.addEventListener('close', () => {
        if (active) { active.toggle.checked = false; active.toggle.focus(); active = null; }
    });
    confirm.addEventListener('click', async () => {
        if (!active || busy) return;
        const { editor, field, error, markPublished } = active;
        busy = true;
        confirm.disabled = true;
        try {
            const text = field.value.trim();
            const body = new URLSearchParams({
                field: field.name, text, revision: form.elements.Revision.value,
                __RequestVerificationToken: form.elements.__RequestVerificationToken.value
            });
            const response = await fetch(list.dataset.publishUrl, { method: 'POST', body, redirect: 'error' });
            if (!response.ok) {
                throw new Error(response.status === 409 ? 'Settings changed. Copy your draft and reload before publishing.' : 'Could not publish this policy. Check the text and try again.');
            }
            const result = await response.json();
            form.elements.Revision.value = result.revision;
            field.value = text;
            markPublished(text);
            const stamp = new Intl.DateTimeFormat('en-PH', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Asia/Manila' }).format(new Date(result.publishedUtc));
            editor.querySelector('[data-policy-time]').textContent = 'Last published ' + stamp + ' · Manila';
            form.dispatchEvent(new CustomEvent('policy-published', { detail: { field: field.name, text } }));
            window.HoleInHubToasts?.show({ kind: 'success', title: editor.dataset.policyName + ' published', autoDismiss: true });
        } catch (failure) {
            error.textContent = failure instanceof TypeError ? 'Could not reach the server. Your draft is still here.' : failure.message;
        } finally {
            busy = false;
            confirm.disabled = false;
            dialog.close();
        }
    });
})();
