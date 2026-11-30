(() => {
    const dialog = document.getElementById('class-date-confirmation');
    if (typeof dialog?.showModal === 'function') {
        let form;
        let submitter;
        let confirmed = false;
        document.addEventListener('submit', event => {
            const message = event.target.dataset.confirmMessage;
            if (!message || confirmed) return;
            event.preventDefault();
            form = event.target;
            submitter = event.submitter;
            dialog.querySelector('h2').textContent = (submitter?.textContent.trim() || 'Confirm this change') + '?';
            dialog.querySelector('p').textContent = message;
            dialog.returnValue = '';
            dialog.showModal();
        });
        dialog.addEventListener('close', () => {
            if (dialog.returnValue !== 'confirm') { submitter?.focus(); return; }
            confirmed = true;
            form.requestSubmit(submitter || undefined);
            confirmed = false;
        });
    }

    const dates = document.querySelector('[data-package-count]');
    if (!dates) return;
    const preview = dates.form.querySelector('[data-package-preview]');
    const publish = document.getElementById('publish-package');
    const required = Number(dates.dataset.packageCount);
    function update() {
        const selected = [...dates.querySelectorAll(':checked')];
        publish.disabled = selected.length !== required;
        preview.textContent = publish.disabled
            ? selected.length + ' of ' + required + ' lessons selected'
            : Math.min(...selected.map(input => Number(input.dataset.remaining))) + ' seats available for the full package';
    }
    dates.addEventListener('change', update);
    update();
})();
