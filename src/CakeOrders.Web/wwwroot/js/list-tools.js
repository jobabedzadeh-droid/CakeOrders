(() => {
    'use strict';
    function element(tag, text) {
        const node = document.createElement(tag);
        if (text) node.textContent = text;
        return node;
    }

    function normalize(text) {
        return text.toLowerCase().replace(/[۰-۹٠-٩]/g, digit =>
            String(digit.charCodeAt(0) - (digit >= '۰' ? 0x06f0 : 0x0660)))
            .replace(/ي/g, 'ی').replace(/ك/g, 'ک').replace(/[\u200c\s]+/g, ' ').trim();
    }

    function match(text, query) {
        const value = normalize(text);
        return normalize(query).split(' ').every(term => value.includes(term));
    }

    function addFilters(container, columns, rows, textFor, render, paginationOnly = false) {
        if (!rows.length) return;
        const form = element('form');
        form.className = 'local-list-filters no-print';
        form.setAttribute('role', 'search');
        const searchRow = element('div');
        searchRow.className = 'list-tools-row';
        const search = element('input');
        search.type = 'search';
        search.placeholder = 'جست‌وجو در این فهرست';
        search.setAttribute('aria-label', search.placeholder);
        const clear = element('button', 'پاک‌کردن فیلترها');
        clear.type = 'reset';
        clear.className = 'btn btn-light btn-sm';
        searchRow.append(search, clear);
        const advanced = element('details');
        advanced.className = 'orders-filter-options';
        const summary = element('summary');
        summary.append(document.getElementById('list-filter-summary').content.cloneNode(true));
        const summaryLabel = summary.querySelector('span');
        const fields = element('div');
        fields.className = 'form-grid local-filter-fields';
        const inputs = columns.map(column => {
            const label = element('label', column.label);
            label.className = 'form-field';
            const input = element(column.options ? 'select' : 'input');
            if (column.options) {
                for (const option of ['', ...column.options]) {
                    const item = element('option', option || 'همه');
                    item.value = option;
                    input.append(item);
                }
            } else {
                input.type = 'text';
            }
            label.append(input);
            fields.append(label);
            return input;
        });
        advanced.append(summary, fields);
        const feedback = element('small');
        feedback.setAttribute('role', 'status');
        form.append(searchRow, advanced, feedback);
        if (!paginationOnly) container.before(form);
        const pagination = element('nav');
        pagination.className = 'pagination no-print';
        pagination.setAttribute('aria-label', 'صفحه‌بندی فهرست');
        container.after(pagination);
        const pageSize = 20;
        let page = 1;

        function apply(restoreFocus = false) {
            const filtered = new Set(rows.filter(row => match(textFor(row), search.value) &&
                columns.every((column, i) => column.options
                    ? !inputs[i].value || textFor(row, column.index) === inputs[i].value
                    : match(textFor(row, column.index), inputs[i].value))));
            const totalPages = Math.max(1, Math.ceil(filtered.size / pageSize));
            page = Math.min(page, totalPages);
            const visible = new Set([...filtered].slice((page - 1) * pageSize, page * pageSize));
            rows.forEach(row => render(row, filtered.has(row), visible.has(row)));
            feedback.textContent = filtered.size === rows.length ? '' :
                filtered.size ? filtered.size.toLocaleString('fa-IR') + ' نتیجه' : 'نتیجه‌ای پیدا نشد.';
            summaryLabel.textContent = inputs.some(input => input.value.trim()) ? 'فیلترهای بیشتر · فعال' : 'فیلترهای بیشتر';

            pagination.hidden = totalPages < 2;
            pagination.replaceChildren();
            if (totalPages < 2) return;
            function pageButton(label, target, disabled = false, current = false) {
                const button = element('button', label);
                button.type = 'button';
                button.disabled = disabled;
                if (current) button.setAttribute('aria-current', 'page');
                button.addEventListener('click', () => { page = target; apply(true); });
                pagination.append(button);
            }
            pageButton('قبلی', page - 1, page === 1);
            for (let p = Math.max(1, page - 2); p <= Math.min(totalPages, page + 2); p++) {
                pageButton(p.toLocaleString('fa-IR'), p, false, p === page);
            }
            pageButton('بعدی', page + 1, page === totalPages);
            if (restoreFocus) pagination.querySelector('[aria-current]').focus();
        }
        const resetPage = () => { page = 1; apply(); };
        apply();
        form.addEventListener('input', resetPage);
        form.addEventListener('submit', event => { event.preventDefault(); resetPage(); });
        form.addEventListener('reset', () => setTimeout(resetPage, 0));
    }

    document.querySelectorAll('table[data-list-filter], table[data-list-page]').forEach(table => {
        const headings = [...(table.tHead?.rows[0]?.cells || [])];
        const columns = headings.map((cell, index) => ({ index, label: cell.textContent.trim() }))
            .filter(column => column.label && !['عملیات', 'اقدامات'].includes(column.label));
        const rows = [];
        for (const body of table.tBodies) {
            let current;
            for (const row of body.rows) {
                if (row.cells.length === headings.length && row.cells.length > 1) {
                    current = { row, detailRows: [] };
                    rows.push(current);
                } else if (current && row.cells.length === 1 && row.cells[0].colSpan > 1) {
                    current.detailRows.push(row);
                }
            }
        }
        if (!columns.length) return;
        const container = table.closest('.table-scroll, .table-responsive') || table;
        const cellText = (row, index) => row.cells[index]?.textContent || '';
        addFilters(container, columns, rows, ({row}, index) => index === undefined
            ? columns.map(column => cellText(row, column.index)).join(' ')
            : cellText(row, index), ({row, detailRows}, matched, shown) => {
            [row, ...detailRows].forEach(element => {
                element.classList.toggle('list-filter-hidden', !matched);
                element.classList.toggle('list-page-hidden', matched && !shown);
            });
        }, table.hasAttribute('data-list-page'));
    });

    document.querySelectorAll('[data-notification-filter]').forEach(list => {
        addFilters(list, [{index: 0, label: 'وضعیت خواندن', options: ['خوانده‌نشده', 'خوانده‌شده']}, {index: 1, label: 'تاریخ اعلان'}], [...list.querySelectorAll('article')],
            (row, index) => index === 0
                ? (row.classList.contains('notification-unread') ? 'خوانده‌نشده' : 'خوانده‌شده')
                : index === 1 ? row.querySelector('.notification-content > small')?.textContent || '' : row.textContent,
            (row, matched, shown) => {
                row.classList.toggle('list-filter-hidden', !matched);
                row.classList.toggle('list-page-hidden', matched && !shown);
            });
    });

    const dialog = element('dialog');
    dialog.className = 'receipt-error-dialog';
    dialog.setAttribute('aria-labelledby', 'receipt-error-title');
    const heading = element('h2', 'جزئیات خطای رسید راهکاران');
    heading.id = 'receipt-error-title';
    const message = element('p');
    const closeForm = element('form');
    closeForm.method = 'dialog';
    const close = element('button', 'بستن');
    close.className = 'btn btn-primary';
    closeForm.append(close);
    dialog.append(heading, message, closeForm);
    document.addEventListener('click', event => {
        const trigger = event.target.closest('[data-receipt-error]');
        if (!trigger || dialog.open) return;
        if (!dialog.isConnected) document.body.append(dialog);
        message.textContent = trigger.dataset.receiptError;
        dialog.showModal();
    });
})();
