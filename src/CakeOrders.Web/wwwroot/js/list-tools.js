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

    function addFilters(container, columns, rows, textFor, render) {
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
        const summary = element('summary', 'فیلترهای بیشتر');
        const fields = element('div');
        fields.className = 'form-grid local-filter-fields';
        const inputs = columns.map(column => {
            const label = element('label', column.label);
            label.className = 'form-field';
            const input = element('input');
            input.type = 'text';
            label.append(input);
            fields.append(label);
            return input;
        });
        advanced.append(summary, fields);
        const feedback = element('small');
        feedback.setAttribute('role', 'status');
        form.append(searchRow, advanced, feedback);
        container.before(form);

        function apply() {
            let count = 0;
            rows.forEach(row => {
                const shown = match(textFor(row), search.value) &&
                    columns.every((column, i) => match(textFor(row, column.index), inputs[i].value));
                render(row, shown);
                if (shown) count++;
            });
            feedback.textContent = count === rows.length ? '' :
                count ? count.toLocaleString('fa-IR') + ' نتیجه' : 'نتیجه‌ای پیدا نشد.';
            summary.textContent = inputs.some(input => input.value.trim()) ? 'فیلترهای بیشتر · فعال' : 'فیلترهای بیشتر';
        }
        form.addEventListener('input', apply);
        form.addEventListener('submit', event => { event.preventDefault(); apply(); });
        form.addEventListener('reset', () => setTimeout(apply, 0));
    }

    document.querySelectorAll('table[data-list-filter]').forEach(table => {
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
            : cellText(row, index), ({row, detailRows}, shown) => {
            row.classList.toggle('list-filter-hidden', !shown);
            detailRows.forEach(detail => detail.classList.toggle('list-filter-hidden', !shown));
        });
    });

    document.querySelectorAll('[data-notification-filter]').forEach(list => {
        addFilters(list, [{index: 0, label: 'وضعیت خواندن'}], [...list.querySelectorAll('article')],
            (row, index) => index === 0
                ? (row.classList.contains('notification-unread') ? 'خوانده‌نشده' : 'خوانده‌شده')
                : row.textContent,
            (row, shown) => row.classList.toggle('list-filter-hidden', !shown));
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
