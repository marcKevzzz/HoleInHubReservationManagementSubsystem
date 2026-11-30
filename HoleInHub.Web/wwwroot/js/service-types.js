(() => {
    const dialog = document.querySelector('[data-service-types]');
    const trigger = document.querySelector('[data-open-service-types]');
    if (!dialog || !trigger) return;

    const form = dialog.querySelector('form');
    const current = form.elements.currentName;
    const name = form.elements.name;
    const cancelRename = form.querySelector('[data-cancel-type-rename]');
    const save = form.querySelector('[data-save-service-type]');
    const removal = document.querySelector('[data-confirm-service-type-removal]');
    const removalForm = removal.querySelector('form');
    const remove = removalForm.querySelector('[type=submit]');
    const list = dialog.querySelector('[data-service-type-list]');
    let removeTrigger;
    function editType(value = '') {
        current.value = name.value = value;
        cancelRename.hidden = !value;
        save.textContent = value ? 'Save name' : 'Add service type';
        name.focus();
        if (value) name.select();
    }

    trigger.addEventListener('click', () => dialog.showModal());
    dialog.addEventListener('click', event => {
        const rename = event.target.closest('[data-rename-type]');
        if (rename) editType(rename.dataset.renameType);
        const selected = event.target.closest('[data-remove-type]:not(:disabled)');
        if (selected) {
            removeTrigger = selected;
            removalForm.elements.name.value = selected.dataset.removeType;
            removal.querySelector('p').textContent = 'Remove “' + selected.dataset.removeType + '” from the service type list?';
            removal.showModal();
        }
        if (event.target.closest('[data-close-service-types]')) dialog.close();
    });
    removal.querySelector('[data-cancel-type-removal]').addEventListener('click', () => removal.close());
    removal.addEventListener('close', () => {
        if (removeTrigger?.isConnected) removeTrigger.focus();
        else name.focus();
    });
    removal.addEventListener('cancel', event => {
        if (remove.disabled) event.preventDefault();
    });
    removalForm.addEventListener('submit', async event => {
        event.preventDefault();
        if (remove.disabled) return;
        const data = new FormData(removalForm);
        const selected = removeTrigger;
        remove.disabled = true;
        const cancel = removal.querySelector('[data-cancel-type-removal]');
        cancel.disabled = true;
        try {
            const response = await fetch(removalForm.action, { method: 'POST', body: data, headers: { Accept: 'application/json' } });
            const result = await response.json();
            if (!response.ok) throw Error(result.error || 'Reload and try again.');
            selected.closest('li').remove();
            list.hidden = !list.children.length;
            dialog.querySelector('[data-service-type-empty]').hidden = !list.hidden;
            removal.close();
            if (current.value === result.removed) editType();
            window.HoleInHubToasts?.show({ kind: 'success', title: 'Service type removed', message: result.removed, dialog });
        } catch (error) {
            window.HoleInHubToasts?.show({ kind: 'error', title: 'Service type could not be removed', message: error.message, dialog: removal });
        } finally {
            remove.disabled = false;
            cancel.disabled = false;
        }
    });
    cancelRename.addEventListener('click', () => editType());
    dialog.addEventListener('close', () => trigger.focus());
    if (dialog.dataset.reopen === 'true') {
        dialog.showModal();
        const url = new URL(window.location.href);
        url.searchParams.delete('manageTypes');
        history.replaceState(history.state, '', url);
    }
})();
