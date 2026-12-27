(() => {
    'use strict';

    const selector = 'input[data-money]';
    const numericInputs = new WeakMap();
    const supportsFormData = 'FormDataEvent' in window;

    function ungroup(value) {
        return value.replace(/[۰-۹٠-٩]/g, digit => String(digit.charCodeAt(0) - (digit >= '۰' ? 0x06f0 : 0x0660)))
            .replace(/[,\u066c\s]/g, '')
            .replace(/\u066b/g, '.');
    }

    function getValue(input) {
        const value = ungroup(input.value);
        return /^-?\d+\.$/.test(value) ? value.slice(0, -1) : value;
    }

    function group(value) {
        return ungroup(value).replace(
            /^(-?)(\d*)(\.\d*)?$/,
            (_, sign, whole, fraction = '') => sign + whole.replace(/\B(?=(\d{3})+(?!\d))/g, ',') + fraction
        );
    }

    function syncValidity(input) {
        const nativeNumber = numericInputs.get(input);
        if (!nativeNumber) return;

        const value = getValue(input);
        nativeNumber.value = value;
        const invalidNumber = value !== '' && nativeNumber.value === '';
        input.setCustomValidity(invalidNumber ? 'مبلغ را به‌صورت عدد وارد کنید.' : nativeNumber.validationMessage);
    }

    function setValue(input, value) {
        const text = String(value ?? '');
        input.value = numericInputs.has(input) ? group(text) : text;
        syncValidity(input);
    }

    function visiblePosition(text, position) {
        let index = 0;
        while (position > 0 && index < text.length) {
            if (text[index] !== ',') position--;
            index++;
        }
        return index;
    }

    function enable(input) {
        if (!supportsFormData || numericInputs.has(input)) return;

        // A detached number input keeps the original minimum, maximum and decimal step rules.
        const nativeNumber = input.cloneNode(false);
        nativeNumber.readOnly = false;
        nativeNumber.disabled = false;
        numericInputs.set(input, nativeNumber);
        const initialValue = input.value;
        input.type = 'text';
        input.dir = 'ltr';
        input.inputMode = input.step.includes('.') || input.step === 'any' ? 'decimal' : 'numeric';
        setValue(input, initialValue);

        input.addEventListener('input', () => {
            const previous = input.value;
            const start = ungroup(previous.slice(0, input.selectionStart)).length;
            const end = ungroup(previous.slice(0, input.selectionEnd)).length;
            setValue(input, previous);
            if (input.value !== previous) {
                input.setSelectionRange(visiblePosition(input.value, start), visiblePosition(input.value, end));
            }
        });
    }

    // Both native submission and new FormData(form) receive values without visual separators.
    document.addEventListener('formdata', event => {
        for (const input of event.target.elements) {
            if (numericInputs.has(input) && input.name && !input.matches(':disabled')) {
                event.formData.set(input.name, getValue(input));
            }
        }
    }, true);

    document.addEventListener('reset', event => {
        setTimeout(() => {
            for (const input of event.target.elements) {
                if (numericInputs.has(input)) setValue(input, input.value);
            }
        }, 0);
    }, true);

    document.querySelectorAll(selector).forEach(enable);
    window.MoneyInputs = { enable, getValue, setValue };
})();
