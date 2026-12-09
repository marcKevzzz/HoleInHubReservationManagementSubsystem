window.HoleInHubImageViewer = function (viewer) {
    const content = viewer.querySelector('[data-viewer-content]');
    const dismiss = viewer.querySelector('[data-viewer-close]');
    const canAnimate = () => window.gsap && !window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    let motion;
    function close() {
        if (!viewer.open) return;
        content.querySelectorAll('video').forEach(video => video.pause());
        motion?.kill();
        if (canAnimate()) {
            motion = window.gsap.to(content, {opacity:0, scale:.96, duration:.2, ease:'power2.in', onComplete:()=>viewer.close()});
        } else viewer.close();
    }
    function show(figures) {
        if (!figures.length || viewer.open) return;
        motion?.kill();
        window.gsap?.set(content, {clearProps:'all'});
        content.replaceChildren(...figures);
        figures[0].append(dismiss);
        viewer.showModal();
        if (canAnimate()) {
            motion = window.gsap.fromTo(content, {opacity:0, scale:.94, y:12, transformOrigin:'center'},
                {opacity:1, scale:1, y:0, duration:.36, ease:'power3.out', clearProps:'all'});
        }
    }
    dismiss.addEventListener('click', close);
    viewer.addEventListener('click', event => { if (event.target === viewer || event.target === content) close(); });
    viewer.addEventListener('cancel', event => { event.preventDefault(); close(); });
    viewer.addEventListener('close', () => {
        if (viewer.open) return;
        viewer.append(dismiss);
        content.replaceChildren();
    });
    return { show, close };
};

(() => {
    const viewer = document.querySelector('[data-photo-lightbox] [data-image-viewer]');
    if (!viewer) return;
    const lightbox = window.HoleInHubImageViewer(viewer);
    document.addEventListener('click', event => {
        const trigger = event.target.closest('[data-photo-preview]');
        const source = trigger?.querySelector('img');
        if (!source?.getAttribute('src') || event.defaultPrevented || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        const figure = document.createElement('figure');
        const image = document.createElement('img');
        image.src = source.currentSrc || source.src;
        image.alt = trigger.getAttribute('aria-label')?.replace(/^Enlarge /, '') || source.alt;
        figure.append(image);
        lightbox.show([figure]);
    });
})();

window.HoleInHubEditorGallery = function (form, notify, shake) {
    const gallery = form.querySelector('[data-service-gallery]');
    const add = form.querySelector('[data-image-add]');
    const input = form.querySelector('[data-service-uploads]');
    const imageError = form.querySelector('[data-images-error]');
    const viewer = form.parentElement.querySelector('[data-image-viewer]');
    const imageViewer = window.HoleInHubImageViewer(viewer);
    const details = form.querySelector('.service-detail-fields');
    if (details && typeof ResizeObserver === 'function') {
        const observer = new ResizeObserver(() => {
            if (window.innerWidth <= 760) { gallery.style.removeProperty('--service-gallery-height'); return; }
            const optionalHeight = [...form.querySelectorAll('[data-deposit-value]')].reduce((sum, element) => {
                if (!element || element.hidden) return sum;
                const gap = element.parentElement ? parseFloat(getComputedStyle(element.parentElement).rowGap) || 0 : 0;
                return sum + element.getBoundingClientRect().height + gap;
            }, 0);
            const height = details.getBoundingClientRect().bottom - gallery.getBoundingClientRect().top - optionalHeight;
            gallery.style.setProperty('--service-gallery-height', Math.max(280, height) + 'px');
        });
        observer.observe(details);
    }
    const icon = name => name === 'delete' ? '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5" aria-hidden="true"><path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13M10 10v7m4-7v7"/></svg>' : '';
    const cover = form.querySelector('[name="BookingCoverClip"]');
    const items = [...gallery.querySelectorAll('[data-service-image]')].map(row => {
        const media = row.querySelector('img, video');
        return {
            path: row.dataset.path, clip: row.dataset.clip, filename: row.dataset.filename, src: media.src,
            video: row.dataset.video === 'true', poster: media.getAttribute('poster'), label: media.getAttribute('aria-label')
        };
    });
    let dragged = -1;
    function move(from, to) {
        if (!items[to] || from === to || !!items[from].clip !== !!items[to].clip) return;
        items.splice(to, 0, items.splice(from, 1)[0]); render();
    }
    function setPrimary(item) {
        cover.value = item.clip || '';
        if (!item.clip) items.unshift(...items.splice(items.indexOf(item), 1));
        render();
    }
    function removeItem(item) {
        if (item.file) URL.revokeObjectURL(item.src);
        if (item.clip && item.clip === cover.value) cover.value = '';
        items.splice(items.indexOf(item), 1);
        render();
    }
    function isPrimary(item) {
        return cover.value ? item.clip === cover.value : item === items.find(entry => !entry.video);
    }
    function showMedia(entries) {
        const figures = entries.map(item => {
            const figure = document.createElement('figure');
            const media = document.createElement(item.video ? 'video' : 'img');
            media.src = item.src;
            figure.append(media);
            if (item.video) {
                media.controls = media.playsInline = true;
                media.preload = 'metadata';
                if (item.poster) media.poster = item.poster;
                media.setAttribute('aria-label', item.label || 'Gallery video');
            } else media.alt = 'Gallery photo';
            const actions = document.createElement('div');
            actions.className = 'service-viewer-actions';
            function addAction(label, action) {
                const button = document.createElement('button');
                button.type = 'button';
                button.className = 'service-viewer-primary';
                button.textContent = label;
                button.addEventListener('click', () => { action(item); imageViewer.close(); });
                actions.append(button);
            }
            if ((!item.video || item.clip) && !isPrimary(item)) addAction('Set as primary', setPrimary);
            if (entries.length > 1) addAction('Remove', removeItem);
            if (actions.childElementCount) figure.append(actions);
            const caption = document.createElement('figcaption');
            caption.className = 'service-viewer-filename';
            caption.textContent = item.filename;
            figure.append(caption);
            return figure;
        });
        const image = figures[0]?.querySelector('img');
        if (image?.decode) image.decode().then(() => imageViewer.show(figures), () => imageViewer.show(figures));
        else imageViewer.show(figures);
    }
    function render() {
        gallery.replaceChildren();
        const transfer = new DataTransfer();
        const limit = items.length > 5 ? 4 : items.length;
        gallery.dataset.count = String(limit);
        gallery.style.setProperty('--gallery-rows', String(Math.max(1, limit)));
        items.forEach(item => {
            if (item.clip) {
                const clip = document.createElement('input');
                clip.type = 'hidden';
                clip.name = 'BookingClips';
                clip.value = item.clip;
                gallery.append(clip);
                return;
            }
            const order = document.createElement('input'); order.type = 'hidden'; order.name = 'ImageOrder';
            if (item.file) { order.value = 'upload:' + transfer.files.length; transfer.items.add(item.file); }
            else { order.value = item.path; const retained = document.createElement('input'); retained.type = 'hidden'; retained.name = 'Images'; retained.value = item.path; gallery.append(retained); }
            gallery.append(order);
        });
        items.slice(0, limit).forEach((item, index) => {
            const tile = document.createElement('figure'); tile.className = 'service-image-tile';
            const open = document.createElement('button'); open.type = 'button'; open.className = 'service-image-open';
            open.setAttribute('aria-label', item.video ? 'Play ' + (item.label || 'gallery video ' + (index + 1)) : 'Enlarge image ' + (index + 1));
            if (item.video && !item.poster) {
                const video = document.createElement('video');
                video.src = item.src + '#t=0.1';
                video.preload = 'metadata'; video.muted = video.playsInline = true;
                video.setAttribute('aria-hidden', 'true'); open.append(video);
            } else {
                const image = document.createElement('img'); image.src = item.poster || item.src; image.alt = ''; open.append(image);
            }
            if (item.video) {
                const label = document.createElement('span'); label.className = 'service-video-label'; label.textContent = 'Play video'; open.append(label);
            }
            const overflow = items.length > 5 && index === limit - 1;
            if (overflow) {
                const more = document.createElement('button');
                more.type = 'button';
                more.className = 'service-image-more';
                more.textContent = '+' + (items.length - limit);
                more.setAttribute('aria-label', 'Show all ' + items.length + ' media items');
                more.addEventListener('click', () => showMedia(items));
                tile.append(more);
            }
            open.addEventListener('click', () => showMedia([item]));
            tile.append(open);
            gallery.append(tile);
            tile.draggable = true;
            const remove = document.createElement('button'); remove.type = 'button'; remove.className = 'service-image-delete'; remove.innerHTML = icon('delete'); remove.setAttribute('aria-label', 'Delete ' + (item.video ? 'video ' : 'image ') + (index + 1));
            remove.addEventListener('click', () => removeItem(item));
            tile.append(remove);
            if (!item.video) {
                const primary = document.createElement('button'); primary.type = 'button'; primary.className = 'service-image-primary'; primary.textContent = isPrimary(item) ? 'Primary' : 'Set primary'; primary.disabled = isPrimary(item);
                primary.addEventListener('click', () => setPrimary(item));
                tile.append(primary);
            }
            tile.addEventListener('dragstart', event => { dragged = index; event.dataTransfer.effectAllowed = 'move'; event.dataTransfer.setData('text/plain', String(index)); });
            tile.addEventListener('dragover', event => { if (dragged >= 0) { event.preventDefault(); event.dataTransfer.dropEffect = 'move'; } });
            tile.addEventListener('drop', event => { event.preventDefault(); if (dragged >= 0) move(dragged, index); dragged = -1; });
            tile.addEventListener('dragend', () => { dragged = -1; });
            tile.addEventListener('keydown', event => { if (event.altKey && ['ArrowLeft','ArrowRight'].includes(event.key)) { event.preventDefault(); move(index, Math.max(0, Math.min(items.length - 1, index + (event.key === 'ArrowLeft' ? -1 : 1)))); } });
            tile.title = 'Drag to reorder · Alt + Left or Right to reorder with keyboard';
        });
        input.files = transfer.files;
        gallery.append(add);
    }
    input.addEventListener('change', () => {
        const files = [...input.files];
        const isMp4 = file => file.type === 'video/mp4' || (!file.type && /\.mp4$/i.test(file.name));
        if (items.filter(item => !item.clip).length + files.length > 8 || files.some(file => isMp4(file)
            ? file.size > 12582912 : !['image/jpeg','image/png','image/webp'].includes(file.type) || file.size > 4194304)
            || files.concat(items.filter(item => item.file).map(item => item.file)).reduce((sum, file) => sum + file.size, 0) > 20971520) {
            imageError.textContent = 'Use up to 8 files, 4 MB per photo, 12 MB per MP4, and 20 MB total.'; notify(imageError.textContent, 'Media not added');
            shake(gallery);
        } else {
            const uploads = files.map(file => ({ file, filename: file.name, src: URL.createObjectURL(file), video: isMp4(file) }));
            items.splice(items.filter(item => !item.clip).length, 0, ...uploads);
            imageError.textContent = '';
        }
        render();
    });
    render();
    window.addEventListener('pagehide', () => items.filter(item => item.file).forEach(item => URL.revokeObjectURL(item.src)));
    return { hasPhoto: () => items.some(item => !item.video), gallery, imageError, input };
};
