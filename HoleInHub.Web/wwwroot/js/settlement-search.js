(() => {
    const form = document.querySelector('[data-settlement-search]');
    if (!form) return;
    const input = form.elements.reference;
    const results = document.querySelector('[data-settlement-results]');
    const status = document.querySelector('[data-settlement-search-status]');
    let timer;
    let pending;

    function cancel() {
        clearTimeout(timer);
        pending?.abort();
        pending = null;
        results.removeAttribute('aria-busy');
        status.hidden = true;
    }

    async function search() {
        cancel();
        const url = new URL(form.action);
        const term = input.value.trim();
        if (term) url.searchParams.set(input.name, term);
        const request = new AbortController();
        pending = request;
        results.setAttribute('aria-busy', 'true');
        const timeout = setTimeout(() => request.abort(), 10000);
        try {
            const response = await fetch(url, { signal: request.signal, cache: 'no-store' });
            if (!response.ok || response.redirected) throw new Error('Search unavailable');
            const page = new DOMParser().parseFromString(await response.text(), 'text/html');
            const found = page.querySelector('[data-settlement-results]');
            if (!found) throw new Error('Search unavailable');
            if (pending !== request || request.signal.aborted) return;
            results.replaceChildren(...found.childNodes);
            history.replaceState(history.state, '', url);
        } catch {
            if (pending !== request) return;
            status.textContent = 'Search is unavailable. Press Enter to try again.';
            status.hidden = false;
        } finally {
            clearTimeout(timeout);
            if (pending === request) {
                pending = null;
                results.removeAttribute('aria-busy');
            }
        }
    }

    function schedule(event) {
        cancel();
        if (!event.isComposing) timer = setTimeout(search, 350);
    }

    input.addEventListener('input', schedule);
    input.addEventListener('compositionstart', cancel);
    input.addEventListener('compositionend', schedule);
    form.addEventListener('submit', event => {
        event.preventDefault();
        void search();
    });
})();
