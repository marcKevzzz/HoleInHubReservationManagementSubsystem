(() => {
    const editor = document.querySelector('[data-booking-media-editor]');
    if (!editor) return;
    const library = JSON.parse(editor.querySelector('[data-booking-clip-library]').textContent);
    const slots = [...editor.querySelectorAll('[data-clip-slot]')];
    const selects = slots.map(slot => slot.querySelector('select'));
    const cover = editor.querySelector('[name=BookingCoverClip]');
    const preview = editor.querySelector('[data-booking-clip-preview]');
    const player = preview.querySelector('video');
    let previewClip;

    function sync(preferred) {
        const selected = selects.map(select => select.value).filter(Boolean);
        const last = selects.findLastIndex(select => select.value);
        slots.forEach((slot, index) => { slot.hidden = index > last + 1; });
        for (const option of cover.options) option.disabled = !!option.value && !selected.includes(option.value);
        if (cover.selectedOptions[0]?.disabled) cover.value = '';
        previewClip = library.find(clip => clip.id === (preferred || cover.value || selected[0]));
        preview.hidden = !previewClip;
        player.pause();
        player.removeAttribute('src');
        player.load();
        player.hidden = true;
    }

    editor.addEventListener('change', event => sync(event.target.value));
    editor.addEventListener('toggle', () => { if (!editor.open) player.pause(); });
    preview.querySelector('button').addEventListener('click', () => {
        if (!previewClip) return;
        player.poster = previewClip.poster;
        player.src = previewClip.source;
        player.hidden = false;
        player.play().catch(() => {});
    });
    sync();
})();
