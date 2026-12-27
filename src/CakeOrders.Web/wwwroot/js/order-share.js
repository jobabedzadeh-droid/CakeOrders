(() => {
    const panel = document.getElementById('order-share');
    if (!panel) return;

    const share = panel.querySelector('[data-share]');
    const caption = panel.querySelector('textarea');
    const images = [...panel.querySelectorAll('[data-share-image]')];
    const filesReady = typeof navigator.share === 'function'
        ? Promise.all(images.map(async image => {
            const response = await fetch(image.href, { credentials: 'same-origin' });
            if (!response.ok) throw new Error('Image fetch failed');
            const blob = await response.blob();
            if (!blob.type.startsWith('image/')) throw new Error('Unexpected image type');
            return new File([blob], image.download, { type: blob.type });
        })).catch(() => null)
        : Promise.resolve(null);

    filesReady.then(files => {
        if (!files || (files.length && !navigator.canShare?.({ files }))) return;
        share.hidden = false;
        share.addEventListener('click', async () => {
            try {
                const payload = { text: caption.value };
                if (files.length) payload.files = files;
                await navigator.share(payload);
            } catch (error) {
                if (error.name !== 'AbortError')
                    AppToast.show('اشتراک‌گذاری انجام نشد. متن را کپی و تصاویر را دانلود کنید.', { tone: 'error' });
            }
        });
    });

    panel.querySelector('[data-copy]').addEventListener('click', async () => {
        try {
            await navigator.clipboard.writeText(caption.value);
            AppToast.show('متن سفارش کپی شد.', { tone: 'success' });
        } catch {
            caption.focus();
            caption.select();
            AppToast.show('متن انتخاب شد. برای کپی از Ctrl+C استفاده کنید.', { tone: 'info' });
        }
    });
})();
