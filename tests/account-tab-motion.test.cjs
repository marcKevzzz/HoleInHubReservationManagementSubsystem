const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');

test('the account tab indicator starts at the previous tab and skips reduced motion', () => {
    for (const reduced of [false, true]) {
        const styles = {}, attrs = new Set();
        const previous = { pathname: '/my-profile', getBoundingClientRect: () => ({ left: 300 }) };
        let finish;
        const current = {
            getBoundingClientRect: () => ({ left: 100 }),
            setAttribute: name => attrs.add(name),
            removeAttribute: name => attrs.delete(name),
            addEventListener: (name, callback) => { if (name === 'animationend') finish = callback; },
        };
        const nav = {
            querySelector: () => current,
            querySelectorAll: () => [previous, current],
            style: { setProperty: (key, value) => styles[key] = value },
        };
        const dataset = { accountFromTab: previous.pathname };
        vm.runInNewContext(fs.readFileSync(require.resolve('../HoleInHub.Web/wwwroot/js/account-tab-motion.js'), 'utf8'), {
            document: { documentElement: { dataset }, querySelector: selector => selector === '.account-navigation' ? nav : null },
            window: { matchMedia: () => ({ matches: reduced }) },
        });
        assert.equal(dataset.accountFromTab, undefined);
        assert.equal(styles['--account-tab-travel'], reduced ? undefined : '200px');
        assert.equal(attrs.has('data-account-tab-arrival'), !reduced);
        finish?.();
        assert.equal(attrs.size, 0);
    }
});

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

test('account navigation keeps its active underline fixed while filter hover indicators still move', () => {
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
        events.pointerover({ pointerType: 'mouse', target: { closest: () => other } });
        assert.equal(styles['--account-indicator-x'], main ? '0px' : '100px');
        events.pointerleave();
        assert.equal(styles['--account-indicator-x'], '0px');
    }
});
