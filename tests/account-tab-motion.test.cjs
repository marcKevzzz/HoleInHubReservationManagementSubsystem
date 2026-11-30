const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');

test('reservation filter closes with Escape and outside press while keeping inside interaction open', () => {
    const events = {}, inside = {};
    let focused = false;
    const menu = { open: true, contains: target => target === inside, querySelector: () => ({ focus() { focused = true; } }) };
    vm.runInNewContext(fs.readFileSync(require.resolve('../HoleInHub.Web/wwwroot/js/account-tab-motion.js'), 'utf8'), {
        document: { querySelector: selector => selector === '.account-filter-menu' ? menu : null, addEventListener: (name, fn) => events[name] = fn },
        window: {},
    });
    events.pointerdown({ target: inside }); assert(menu.open);
    events.keydown({ key: 'Escape' }); assert.equal(menu.open, false); assert(focused);
    menu.open = true;
    events.pointerdown({ target: {} }); assert.equal(menu.open, false);
});

test('the underline follows inactive account tabs and keeps the filter fallback', () => {
    for (const main of [true, false]) {
        const events = {}, styles = {};
        const current = { getBoundingClientRect: () => ({ left: 0, width: 100 }) };
        const other = { getBoundingClientRect: () => ({ left: 100, width: 100 }) };
        const nav = {
            classList: { contains: () => main }, scrollLeft: 0,
            querySelector: selector => selector.includes('aria-current') ? current : null,
            querySelectorAll: () => [current, other],
            getBoundingClientRect: () => ({ left: 0 }),
            style: { setProperty: (key, value) => styles[key] = value }, setAttribute() {},
            addEventListener: (name, fn) => events[name] = fn,
        };
        class ResizeObserver { observe() {} }
        vm.runInNewContext(fs.readFileSync(require.resolve('../HoleInHub.Web/wwwroot/js/account-tab-motion.js'), 'utf8'), {
            document: { querySelector: () => null, querySelectorAll: () => [nav] },
            window: { ResizeObserver }, ResizeObserver, requestAnimationFrame: fn => fn(),
        });
        assert.equal(styles['--account-indicator-width'], main ? '0px' : '100px');
        events.pointerover({ pointerType: 'mouse', target: { closest: () => other } });
        assert.equal(styles['--account-indicator-x'], '100px');
        assert.equal(styles['--account-indicator-width'], '100px');
        events.pointerover({ pointerType: 'mouse', target: { closest: () => current } });
        assert.equal(styles['--account-indicator-width'], main ? '0px' : '100px');
        events.pointerleave();
        assert.equal(styles['--account-indicator-width'], main ? '0px' : '100px');
    }
});
