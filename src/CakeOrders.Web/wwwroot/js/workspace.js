(() => {
    'use strict';

    const sidebar = document.getElementById('workspace-sidebar');
    const toggle = document.getElementById('workspace-nav-toggle');
    const backdrop = document.querySelector('.workspace-backdrop');
    const main = document.getElementById('workspace-main');
    const closeButton = sidebar.querySelector('.workspace-nav-close');
    const skipLink = document.querySelector('.skip-link');
    const mobile = window.matchMedia('(max-width: 979px)');
    const account = document.querySelector('.account-menu');
    const accountToggle = account?.querySelector('summary');

    function setNavigation(open, restoreFocus = false) {
        open = open && mobile.matches;
        sidebar.inert = mobile.matches && !open;
        main.inert = open;
        skipLink.inert = open;
        backdrop.hidden = !open;
        document.body.classList.toggle('workspace-nav-open', open);
        toggle.setAttribute('aria-expanded', String(open));
        if (open) {
            sidebar.setAttribute('role', 'dialog');
            sidebar.setAttribute('aria-modal', 'true');
            requestAnimationFrame(() => {
                if (toggle.getAttribute('aria-expanded') === 'true') closeButton.focus({ preventScroll: true });
            });
        } else {
            sidebar.removeAttribute('role');
            sidebar.removeAttribute('aria-modal');
        }
        if (restoreFocus && mobile.matches) toggle.focus();
    }

    toggle.addEventListener('click', () => setNavigation(true));
    document.querySelectorAll('[data-nav-close]').forEach(button => {
        button.addEventListener('click', () => setNavigation(false, true));
    });
    mobile.addEventListener('change', () => setNavigation(false));
    setNavigation(false);

    document.addEventListener('keydown', event => {
        if (event.key === 'Tab' && toggle.getAttribute('aria-expanded') === 'true') {
            const focusable = [...sidebar.querySelectorAll('a[href], button, summary')]
                .filter(element => element.getClientRects().length > 0);
            const first = focusable[0];
            const last = focusable.at(-1);
            if (event.shiftKey && document.activeElement === first) {
                event.preventDefault();
                last.focus();
            } else if (!event.shiftKey && document.activeElement === last) {
                event.preventDefault();
                first.focus();
            }
        }

        if (event.key === 'Escape' && toggle.getAttribute('aria-expanded') === 'true') {
            event.preventDefault();
            setNavigation(false, true);
        } else if (event.key === 'Escape' && account?.open) {
            account.open = false;
            accountToggle.focus();
        }
    });
    document.addEventListener('click', event => {
        if (account?.open && !account.contains(event.target)) account.open = false;
    });

    const badges = [...document.querySelectorAll('#navUnreadBadge, #topUnreadBadge')];
    const notificationCursorKey = `cakeorders:notifications:${document.body.dataset.notificationRecipient}`;
    let lastNotificationId;
    try {
        lastNotificationId = sessionStorage.getItem(notificationCursorKey);
    } catch { /* Continue with an in-memory cursor. */ }

    async function refreshUnread() {
        try {
            const url = new URL(unreadUrl, location.origin);
            if (lastNotificationId) url.searchParams.set('afterId', lastNotificationId);
            const response = await fetch(url, {
                credentials: 'same-origin'
            });
            if (!response.ok) return;
            const data = await response.json();
            const count = Number(data?.count || 0);
            for (const notification of data.notifications || []) {
                window.AppToast?.show(notification.message, {
                    title: notification.title, url: notification.url
                });
                lastNotificationId = notification.id;
            }
            if (lastNotificationId) {
                try { sessionStorage.setItem(notificationCursorKey, lastNotificationId); }
                catch { /* Continue with an in-memory cursor. */ }
            }
            badges.forEach(badge => {
                badge.hidden = count <= 0;
                badge.textContent = count > 99 ? '۹۹+' : count.toLocaleString('fa-IR');
            });
        } catch {
            // Keep the last known count when the connection is unavailable.
        }
    }
    const unreadUrl = document.body.dataset.unreadUrl;
    if (badges.length && unreadUrl) {
        refreshUnread();
        setInterval(refreshUnread, 15000);
    }
})();
