(() => {
    const trigger = document.querySelector('.profile-link') || document.querySelector('.staff-user-trigger');
    const popup = document.querySelector('#account-menu') || document.querySelector('#staff-user-menu');
    const hasPopup = trigger && popup && typeof popup.showPopover === 'function';
    const confirmation = document.querySelector('#logout-confirmation');
    const logoutForm = document.querySelector('#account-logout-form');
    let returnToPopup = false;
    let logoutTrigger;
    let openOnPointerDown = false;
    function open() {
        popup.showPopover();
        trigger.setAttribute('aria-expanded', 'true');
        window.HoleInHubMotion?.enter(popup, { y: -12, opacity: .6, duration: .3 });
    }
    if (hasPopup) {
        trigger.addEventListener('pointerdown', () => { openOnPointerDown = popup.matches(':popover-open'); });
        trigger.setAttribute('aria-controls', popup.id);
        trigger.setAttribute('aria-expanded', 'false');
        trigger.addEventListener('click', event => {
            if (event.button || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
            event.preventDefault();
            const wasOpen = event.detail > 0 ? openOnPointerDown : popup.matches(':popover-open');
            openOnPointerDown = false;
            if (wasOpen) popup.hidePopover();
            else {
                open();
                if (event.detail === 0) popup.querySelector('a[href]:not([aria-disabled=true]),button')?.focus({ preventScroll: true });
            }
        });
        popup.addEventListener('toggle', event => trigger.setAttribute('aria-expanded', String(event.newState === 'open')));
        popup.addEventListener('click', event => {
            if (event.target.closest('[data-account-placeholder]')) { event.preventDefault(); return; }
            const link = event.target.closest('a[href]');
            if (link && !event.defaultPrevented && !event.button && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey
                && !link.hasAttribute('download') && (!link.target || link.target === '_self')) {
                // The popover is in the top layer, above the page-transition cover.
                popup.hidePopover();
                trigger.setAttribute('aria-expanded', 'false');
            }
        });
        popup.addEventListener('keydown', event => {
            if (event.key === 'Escape') {
                event.preventDefault();
                event.stopPropagation();
                popup.hidePopover();
                trigger.focus({ preventScroll: true });
            }
        });
        // Tab moves out of this nonmodal popup normally; native popover handles outside clicks and Escape.
        popup.addEventListener('focusout', event => {
            if (event.relatedTarget && !popup.contains(event.relatedTarget) && event.relatedTarget !== trigger) popup.hidePopover();
        });
        window.addEventListener('scroll', () => { if (popup.matches(':popover-open')) popup.hidePopover(); }, { passive: true });
    }
    if (typeof confirmation?.showModal === 'function' && logoutForm) {
        logoutForm.addEventListener('submit', event => {
            if (event.submitter?.hasAttribute('data-confirm-logout')) { returnToPopup = false; logoutTrigger = null; return; }
            event.preventDefault();
            logoutTrigger = event.submitter || logoutForm.querySelector('button');
            returnToPopup = Boolean(hasPopup && popup.matches(':popover-open'));
            if (returnToPopup) popup.hidePopover();
            confirmation.showModal();
            window.ScrollSmoother?.get()?.paused(true, true);
            window.HoleInHubMotion?.enter(confirmation, { opacity: .65 });
        });
        confirmation.querySelectorAll('[data-cancel-logout]').forEach(button => button.addEventListener('click', () => confirmation.close()));
        confirmation.addEventListener('close', () => {
            window.ScrollSmoother?.get()?.paused(Boolean(document.querySelector('dialog:modal, #site-menu[open]')));
            if (returnToPopup) open();
            returnToPopup = false;
            logoutTrigger?.focus({ preventScroll: true });
            logoutTrigger = null;
        });
    }

    const badges = document.querySelectorAll('[data-customer-unread]');
    if (badges.length) {
        let refreshing = false;
        let readVersion = 0;
        function showUnread(count) {
            for (const badge of badges) {
                badge.querySelector('[data-unread-count]').textContent = count > 99 ? '99+' : String(count);
                badge.hidden = count === 0;
            }
        }
        async function refreshUnread() {
            if (document.hidden || refreshing) return;
            refreshing = true;
            const version = readVersion;
            try {
                const response = await fetch('/notifications/unread', { signal: AbortSignal.timeout(5000) });
                if (response.ok && !response.redirected) {
                    const status = await response.json();
                    if (version === readVersion && Number.isInteger(status.count)) showUnread(status.count);
                }
            } catch { /* Keep the last known badge state when the network is unavailable. */ }
            finally { refreshing = false; }
        }
        document.addEventListener('notifications:read', event => {
            readVersion++;
            showUnread(event.detail);
        });
        document.addEventListener('visibilitychange', refreshUnread);
        window.addEventListener('focus', refreshUnread);
        window.setInterval(refreshUnread, 20000);
        if ([...badges].some(badge => badge.hasAttribute?.('data-unread-deferred'))) void refreshUnread();
    }

    window.addEventListener('pageshow', () => {
        returnToPopup = false;
        logoutTrigger = null;
        if (hasPopup) popup.hidePopover();
        if (confirmation?.open) confirmation.close();
    });
})();
