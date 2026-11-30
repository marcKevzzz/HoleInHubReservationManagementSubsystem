const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');

test('settlement search debounces typing, aborts stale requests and restores the queue when cleared', async () => {
    const events = {};
    const timers = new Map();
    const requests = [];
    let timerId = 0;
    let displayed;
    let currentUrl;
    const input = { name: 'reference', value: '', addEventListener: (name, fn) => { events[name] = fn; } };
    const form = { action: 'https://localhost/staff/review-queue/settlement', elements: { reference: input }, addEventListener() {} };
    const results = { setAttribute() {}, removeAttribute() {}, replaceChildren: value => { displayed = value; } };
    const status = {};
    const elements = { '[data-settlement-search]': form, '[data-settlement-results]': results, '[data-settlement-search-status]': status };
    vm.runInNewContext(fs.readFileSync(require.resolve('../HoleInHub.Web/wwwroot/js/settlement-search.js'), 'utf8'), {
        document: { querySelector: selector => elements[selector] },
        URL,
        AbortController,
        setTimeout(fn, delay) { timers.set(++timerId, { fn, delay }); return timerId; },
        clearTimeout(id) { timers.delete(id); },
        fetch(url, { signal }) {
            return new Promise(resolve => { requests.push({ url, signal, resolve }); });
        },
        DOMParser: class {
            parseFromString(value) { return { querySelector: () => ({ childNodes: [value] }) }; }
        },
        history: { replaceState(_state, _title, url) { currentUrl = url; } }
    });
    function type(value) { input.value = value; events.input({ isComposing: false }); }
    function runDebounce() {
        const pending = [...timers].filter(([, timer]) => timer.delay === 350);
        assert.equal(pending.length, 1);
        const [id, timer] = pending[0];
        timers.delete(id);
        return timer.fn();
    }
    function respond(index, value) { requests[index].resolve({ ok: true, text: async () => value }); }

    type('Al');
    type('Alex Santos');
    assert.equal(requests.length, 0);
    const first = runDebounce();
    assert.equal(requests[0].url.searchParams.get('reference'), 'Alex Santos');
    type('');
    assert.equal(requests[0].signal.aborted, true);
    const second = runDebounce();
    respond(1, 'All visits');
    await second;
    respond(0, 'Old matches');
    await first;
    assert.equal(displayed, 'All visits');
    assert.equal(currentUrl.search, '');
});
