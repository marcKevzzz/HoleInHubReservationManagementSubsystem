function notificationAge(receivedAt, now = Date.now(), locale = 'en') {
    const seconds = Math.max(0, Math.floor((now - Date.parse(receivedAt)) / 1000));
    if (!Number.isFinite(seconds)) return '';
    const format = new Intl.RelativeTimeFormat(locale, { numeric: seconds < 60 ? 'auto' : 'always', style: 'narrow' });
    for (const [unit, size] of [['year', 31536000], ['week', 604800], ['day', 86400], ['hour', 3600], ['minute', 60]]) {
        if (seconds >= size) return format.format(-Math.floor(seconds / size), unit);
    }
    return format.format(0, 'second');
}
if (typeof module !== 'undefined') module.exports = notificationAge;
if (typeof document !== 'undefined') (() => {
    const update = () => {
        if (document.hidden) return;
        for (const node of document.querySelectorAll('[data-received-at]')) {
            node.textContent = notificationAge(node.dataset.receivedAt, Date.now(), document.documentElement.lang || 'en');
        }
    };
    update();
    let timer = setInterval(update, 60000);
    document.addEventListener('notifications:updated', update);
    document.addEventListener('visibilitychange', update);
    window.addEventListener('pagehide', () => clearInterval(timer));
    window.addEventListener('pageshow', event => { if (event.persisted) { update(); timer = setInterval(update, 60000); } });
})();
