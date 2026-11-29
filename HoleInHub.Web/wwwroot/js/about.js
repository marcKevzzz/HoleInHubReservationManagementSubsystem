(() => {
    const viewport = document.querySelector('.about-story-window');
    const { gsap, ScrollTrigger } = window;
    if (!viewport || !gsap || !ScrollTrigger) return;

    const track = viewport.querySelector('.about-stories');
    const panels = [...track.children];

    gsap.matchMedia().add('(prefers-reduced-motion: no-preference)', () => {
        function reveal(target) {
            if (target.tagName === 'IMG') {
                if (target.closest('.about-panel-inset')) {
                    return gsap.fromTo(target, { scale: .78 }, {
                        scale: 1, duration: .95, ease: 'power2.in', paused: true,
                    });
                }
                return gsap.fromTo(target, { opacity: .45, clipPath: 'inset(0 8% 0 0)' }, {
                    opacity: 1, clipPath: 'inset(0 0% 0 0)', duration: .85, ease: 'power3.out', paused: true,
                });
            }
            const words = target.querySelectorAll('.split-word');
            if (words.length) {
                return gsap.fromTo(words, { yPercent: 110 }, {
                    yPercent: 0, duration: .68, stagger: { amount: Math.min(.48, words.length * .055) },
                    ease: 'power3.out', paused: true,
                });
            }
            return gsap.fromTo(target, { opacity: .2, y: 14 }, {
                opacity: 1, y: 0, duration: .65, ease: 'power2.out', paused: true,
            });
        }
        const intro = panels[0];
        const entrance = gsap.timeline({ paused: true });
        for (const [selector, at] of [['img', 0], ['h1', .12], ['p', .28]]) {
            entrance.add(reveal(intro.querySelector(selector)).paused(false), at);
        }
        let active = true;
        window.afterPageArrival(() => { if (active) entrance.play(); });

        const reveals = new Map();
        const observer = new IntersectionObserver(entries => {
            for (const { target, isIntersecting, intersectionRatio } of entries) {
                if (!isIntersecting || intersectionRatio < .12) continue;
                observer.unobserve(target);
                reveals.get(target).play();
            }
        }, { threshold: .12 });

        for (const panel of panels.slice(1)) {
            for (const target of panel.querySelectorAll('.about-panel-inset img,h2,p,.about-ending a')) {
                reveals.set(target, reveal(target));
                observer.observe(target);
            }
        }
        const showFocused = event => reveals.get(event.target)?.progress(1);
        viewport.addEventListener('focusin', showFocused);
        return () => {
            active = false;
            observer.disconnect();
            viewport.removeEventListener('focusin', showFocused);
        };
    });

    gsap.matchMedia().add('(min-width: 801px) and (min-height: 600px) and (prefers-reduced-motion: no-preference)', () => {
        viewport.classList.add('about-scroll-active');
        const frames = [];
        for (const panel of panels.filter(panel => !panel.matches('.about-panel-inset,.about-panel-full'))) {
            const image = panel.querySelector(':scope > img');
            const frame = document.createElement('div');
            frame.className = 'about-parallax-frame';
            image.before(frame);
            frame.append(image);
            frames.push(frame);
        }
        const distance = () => track.scrollWidth - viewport.clientWidth;
        const story = gsap.timeline({
            defaults: { ease: 'none' },
            scrollTrigger: {
                trigger: viewport,
                start: 'top top',
                end: () => '+=' + distance(),
                pin: true,
                scrub: 0.35,
                snap: { snapTo: 1 / (panels.length - 1), duration: { min: 0.15, max: 0.45 } },
                invalidateOnRefresh: true,
            },
        });

        story.to(track, { x: () => -distance(), duration: panels.length - 1 }, 0);
        panels.forEach((panel, index) => {
            const start = Math.max(0, index - 1);
            const end = Math.min(panels.length - 1, index + 1);
            for (const image of panel.querySelectorAll('img')) {
                const drift = image.classList.contains('about-support-photo') ? 32 : 15;
                if (image.closest('.about-parallax-frame,.about-panel-full')) gsap.set(image, { scale: 1.32 });
                story.fromTo(image, { xPercent: index === 0 ? 0 : -drift }, {
                    xPercent: index === panels.length - 1 ? 0 : drift,
                    duration: end - start, ease: 'none',
                }, start);
            }
        });

        function revealFocusedPanel(event) {
            const index = panels.indexOf(event.target.closest('.about-panel'));
            if (index < 0) return;
            viewport.scrollLeft = 0;
            const trigger = story.scrollTrigger;
            const progress = index / (panels.length - 1);
            trigger.scroll(trigger.start + (trigger.end - trigger.start) * progress);
            ScrollTrigger.update();
            trigger.getTween()?.progress(1);
        }

        function refreshAfterImageLoad() {
            ScrollTrigger.refresh(true);
        }

        viewport.addEventListener('focusin', revealFocusedPanel);
        viewport.addEventListener('load', refreshAfterImageLoad, true);
        return () => {
            viewport.classList.remove('about-scroll-active');
            track.style.removeProperty('transform');
            for (const frame of frames) frame.replaceWith(frame.firstElementChild);
            viewport.removeEventListener('focusin', revealFocusedPanel);
            viewport.removeEventListener('load', refreshAfterImageLoad, true);
        };
    });
})();
