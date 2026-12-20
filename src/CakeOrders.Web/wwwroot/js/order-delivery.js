(() => {
    const delivery = document.getElementById('DeliveryAt');
    const date = document.getElementById('DeliveryAtPersian');
    const time = document.getElementById('DeliveryTime');
    if (!delivery || !date || !time) return;

    let selectedDate = delivery.value.split('T')[0];
    const syncDelivery = () => {
        delivery.value = selectedDate && time.value ? `${selectedDate}T${time.value}:00` : '';
    };
    time.addEventListener('input', syncDelivery);
    delivery.form.addEventListener('submit', syncDelivery);
    syncDelivery();

    if (window.jQuery && jQuery.fn.persianDatepicker) {
        jQuery(date).persianDatepicker({
            minDate: date.dataset.earliest ? new Date(date.dataset.earliest + 'T00:00:00').getTime() : false,
            format: 'YYYY/MM/DD',
            autoClose: true,
            initialValue: true,
            initialValueType: 'persian',
            onSelect(unixDate) {
                const picked = new Date(unixDate);
                const pad = number => String(number).padStart(2, '0');
                selectedDate = `${picked.getFullYear()}-${pad(picked.getMonth() + 1)}-${pad(picked.getDate())}`;
                syncDelivery();
            }
        });
    } else {
        date.type = 'date';
        date.readOnly = false;
        date.required = true;
        date.value = selectedDate;
        date.min = date.dataset.earliest || '';
        document.querySelector('label[for="DeliveryAtPersian"]').textContent = 'تاریخ تحویل';
        date.addEventListener('input', () => {
            selectedDate = date.value;
            syncDelivery();
        });
    }
})();
