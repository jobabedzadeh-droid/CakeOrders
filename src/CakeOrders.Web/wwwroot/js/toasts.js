(() => {
    const stack = document.getElementById('app-toast-stack');
    if (!stack) return;

    const tones = new Set(['success', 'warning', 'error', 'info']);
    const visible = new Map();

    function show(message, { tone = 'info', title, url } = {}) {
        if (typeof message !== 'string' || !message.trim()) return;
        tone = tones.has(tone) ? tone : 'info';
        const key = JSON.stringify([tone, title, message, url]);
        if (visible.has(key)) return;

        const toast = document.createElement('section');
        toast.className = `app-toast app-toast--${tone}`;
        const content = document.createElement('div');
        content.setAttribute('role', tone === 'error' ? 'alert' : 'status');
        if (title) {
            const heading = document.createElement('strong');
            heading.textContent = title;
            content.append(heading);
        }
        const body = document.createElement('div');
        body.textContent = message;
        content.append(body);

        if (typeof url === 'string' && /^\/(?![\/\\])/.test(url)) {
            const link = document.createElement('a');
            link.href = url;
            link.textContent = 'مشاهدهٔ اعلان';
            content.append(link);
        }

        const close = document.createElement('button');
        close.type = 'button';
        close.className = 'app-toast-close';
        close.setAttribute('aria-label', 'بستن پیام');
        close.textContent = '×';
        toast.append(content, close);

        let timer;
        const dismiss = () => {
            clearTimeout(timer);
            toast.remove();
            visible.delete(key);
        };
        const restartTimer = () => {
            clearTimeout(timer);
            if (tone !== 'error' && !toast.matches(':hover, :focus-within'))
                timer = setTimeout(dismiss, tone === 'success' ? 6500 : 10000);
        };
        close.addEventListener('click', dismiss);
        toast.addEventListener('pointerenter', () => clearTimeout(timer));
        toast.addEventListener('pointerleave', restartTimer);
        toast.addEventListener('focusin', () => clearTimeout(timer));
        toast.addEventListener('focusout', () => queueMicrotask(restartTimer));
        visible.set(key, toast);
        stack.append(toast);
        restartTimer();
    }

    window.AppToast = { show };
    stack.querySelectorAll('[data-toast-seed]').forEach(seed => {
        const tone = [...tones].find(value => seed.classList.contains(`app-toast--${value}`));
        const message = seed.textContent.trim();
        seed.remove();
        show(message, { tone });
    });

    document.addEventListener('invalid', () => {
        show('فیلدهای فرم را بررسی کنید.', { tone: 'error' });
    }, true);
})();
