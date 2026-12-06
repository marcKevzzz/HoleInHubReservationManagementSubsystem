const regularBayClip = { title: 'Tour a Regular bay', src: '/media/bays/bays-1-2-3-a.mp4', poster: '/media/bays/bays-1-2-3-a.webp' };
const simulatorMedia = [
    regularBayClip,
    { title: 'See the simulator bays', src: '/media/facebook/venue-overview.webp', alt: 'Indoor golf simulator bays at Hole In Hub' }
];
const coachingPhoto = { title: 'See a coaching session', src: '/media/facebook/coaching.webp', alt: 'A coach helping a player with their setup' };
const loungePhoto = { title: 'See the lounge seating', src: '/media/facebook/social-seating.webp', alt: 'Lounge seating beside the simulators' };

const venueAnswers = {
    'Simulator': {
        answer: 'Hit a real golf ball from the mat toward the screen. The simulator tracks the shot and shows where it lands on a virtual course. You can practice individual shots or take turns playing a round with friends.',
        media: simulatorMedia,
        followUps: ['First visit', 'Check dates']
    },
    'First visit': {
        answer: 'You can start with a few practice shots or take a lesson to learn grip and setup. Hole In Hub offers individual coaching and small-group lessons. If you need clubs, ask the venue what equipment is available before you visit.',
        media: [coachingPhoto],
        followUps: ['Clubs and equipment', 'Coaching and classes']
    },
    'Clubs and equipment': {
        answer: 'Ask staff before booking if you need clubs or have questions about bringing your own gear. Let them know whether you need left-handed or junior clubs so they can check what is available for your session.',
        links: [['Ask about equipment', '/Home/Contacts']],
        followUps: ['First visit', 'How does the simulator work?']
    },
    'Compare Regular and VIP': {
        answer: 'A Regular bay fits up to eight guests and six players. A VIP bay fits up to ten guests and eight players. Non-playing guests can use the remaining spaces. Each booking needs at least one player.',
        media: [
            regularBayClip,
            { title: 'Tour a VIP bay', src: '/media/bays/vip-a.mp4', poster: '/media/bays/vip-a.webp' }
        ],
        followUps: ['Regular availability', 'VIP availability']
    },
    'Coaching and classes': {
        answer: 'Individual coaching is limited to one guest per booking and can help you get started or work on your game. KPGA group classes run on published dates. Browse the current services for individual, junior and group coaching options.',
        media: [coachingPhoto],
        links: [['Browse coaching services', '/Home/Services']],
        followUps: ['First visit', 'Coaching rates']
    },
    'The lounge': {
        answer: 'The lounge is on the same floor as the simulators. You can take a seat while friends play or stay together after the round. Include spectators in your guest count when you book a bay.',
        media: [loungePhoto],
        links: [['Browse the gallery', '/Home/Gallery']],
        followUps: ['Compare Regular and VIP', 'Private events']
    },
    'Private events': {
        answer: 'For a group outing, you can request several bays together. A whole-shop booking reserves the venue’s full bay set. Ask staff about current private event options and any deposit requirements for your date.',
        media: [{ title: 'See group play at Hole In Hub', src: '/media/facebook/family-play.webp', alt: 'A group playing indoor golf together' }],
        links: [['Ask about a private event', '/Home/Contacts']],
        followUps: ['Compare Regular and VIP', 'Packages']
    },
    'Venue photos and videos': {
        answer: 'Take a look at the simulator bays and the lounge before you visit. Open any preview for a closer look.',
        media: [...simulatorMedia, loungePhoto],
        links: [['Browse the gallery', '/Home/Gallery']],
        followUps: ['How does the simulator work?', 'Compare Regular and VIP']
    },
    'Booking basics': {
        answer: 'Choose a service, date and time, then select your bay and enter your guest count. Ordinary simulator sessions start at 30 minutes and can be booked in half-hour increments. You can request a booking as a guest or sign in to manage it from My reservations. Wait for confirmation before counting on your session.',
        links: [['Start a booking', '/Reservations/Create']],
        followUps: ['Check dates', 'Pending bookings']
    },
    'Booking status': {
        answer: 'Open My reservations if you booked with an account. If you booked as a guest, use your private booking link or find your booking with the email address you used. The booking page shows the latest status, any deposit deadline, and the actions available to you.',
        links: [['My reservations', '/my-reservations'], ['Find a guest booking', '/guest/reservations/find']],
        followUps: ['Pending bookings', 'Lost booking link']
    },
    'Whole-shop deposits': {
        answer: 'Whole-shop rentals require a 50% deposit within 60 minutes of the request. The bays are held together during that window, and the reservation confirms after the deposit is verified. The booking page shows the deadline and payment instructions. In demo mode, the deposit is simulated.',
        links: [['My reservations', '/my-reservations'], ['Find a guest booking', '/guest/reservations/find']],
        followUps: ['Private events', 'Contact staff']
    }
};

const capabilityPrompt = 'What can you do?';
const capabilities = [
    'Here’s what I can help you with:',
    '• Venue and first visits — How simulator golf works, what to expect as a beginner, equipment questions, the lounge, and venue photos and videos.',
    '• Bays and availability — Regular vs. VIP, player and guest limits, planning for larger groups, live availability, and session quotes.',
    '• Services and rates — Coaching and classes, current services, published rates, packages and promos, most-booked bays and services, and where to ask about guest feedback.',
    '• Bookings — How to book as a guest or with an account, where to see your status or recover a guest booking, what Pending means, how to cancel or reschedule, and what to do if you’re running late.',
    '• Events and visits — Private events, whole-shop rentals and deposits, directions, opening hours, phone, email, and social links.',
    '• Staff and chat help — Get staff contact options, save the chat, prepare an email draft for staff, or restart the conversation.'
];
const greetings = [
    'Hi! Planning a visit? Ask me about bays, rates, or how to get here.',
    'Hello! Happy to help you plan a round, find a lesson, or see what’s available.',
    'Hey there! First time at Hole In Hub? I can walk you through how simulator golf works.',
    'Welcome! Ask me a question or choose a topic to get started.'
];
const fallbacks = [
    'I can’t confirm that. Try a venue topic below, or contact staff for help.',
    'I don’t have a reliable answer to that question. Try asking another way or reach out to the venue team.',
    'I’m unsure about that one. You can see what I can help with or ask Hole In Hub staff directly.',
    'I don’t have that detail handy. Pick a topic below to keep exploring, or contact staff for more information.'
];

const contactChannels = [
    { key: 'phone', label: 'Phone', match: /\b(?:phone|cellphone|mobile number|telephone|call|contact number|tel)\b|전화번호/ },
    { key: 'email', label: 'Email', match: /\be[ -]?mail\b|이메일/ },
    { key: 'facebook', label: 'Facebook', match: /\b(?:facebook|fb|messenger)\b|페이스북/ },
    { key: 'instagram', label: 'Instagram', match: /\b(?:instagram|insta|ig)\b|인스타/ },
    { key: 'tiktok', label: 'TikTok', match: /\btik[ -]?tok\b|틱톡/ },
    { key: 'grab', label: 'Grab', match: /^(?:grab)\W*$|\bgrab\s+(?:page|link|profile)\b/ }
];
const contactTopics = ['Contacts', 'Directions', 'Hours', 'Staff', 'Running late'];

function requestedChannels(question) {
    return contactChannels.filter(channel => channel.match.test(question.toLowerCase()));
}

function venueTopic(input) {
    const q = input.toLowerCase().trim();
    if (/\b(?:restart(?: the chat)?|start over|reset (?:the )?chat)\b/.test(q)) return 'Restart';
    if (/^(?:more topics|main menu|menu|show me the menu|show options)[?.! ]*$/.test(q)) return 'Menu';
    if (/\b(?:what can (?:you|u|this chatbot) (?:do|answer|help(?: me| us)? with)|what (?:are you|you[’']?re|you are) (?:capable of|able to do)|what (?:are your|can you tell me about your) capabilities|what (?:questions|topics) (?:can|do) you (?:answer|cover|know about))\b|^(?:help|capabilities)[?.! ]*$|무엇을 도와|어떤 질문|뭘 할 수|어떤 도움/.test(q)) return 'Capabilities';
    if (/\b(cancel(?:led|ed|ling|ing|lation|lations)?|call off)\b/.test(q)) return 'Cancel a booking';
    if (/\b(reschedul\w*|postpone|rebook for|(?:move|change|switch) (?:my |our |the |a |to )?(?:booking|reservation|session|slot|date|time|another day)|schedule change)\b/.test(q)) return 'Reschedule a booking';
    if (/\b(running late|arriv\w* late|minutes? late|going to be late|late arrival|i.m late)\b/.test(q)) return 'Running late';
    if (/\b(lost|missing|recover|find|forgot|resend|never received|didn.t get)\b/.test(q) &&
        /\b(booking|reservation|confirmation|email|(?:my|our|guest) link)\b/.test(q)) return 'Lost booking link';
    if (/\b(pending|awaiting approval|under review|hold expired|hold ended)\b/.test(q)) return 'Pending bookings';
    if (/\b(?:booking status|reservation status|status of (?:my |our |the )?(?:booking|reservation)|(?:my|our) (?:booking|reservation) (?:status|confirmed|approved)|(?:check|track|view|find) (?:my|our) (?:booking|reservation)s?)\b/.test(q)) return 'Booking status';
    if (/\b(?:deposits?|down payment)\b/.test(q) && !/\b(?:refund\w*|card|receipt)\b/.test(q)) return 'Whole-shop deposits';
    if (/\b(?:contact (?:the )?staff|talk to (?:a |your )?(?:human|staff|agent)|customer support)\b/.test(q)) return 'Staff';
    if (requestedChannels(q).length || /\b(?:socials?|social media|contacts?|reach (?:you|them))\b|연락처|문의처/.test(q)) return 'Contacts';
    if (/\b(?:address|directions|located|locations?|where (?:are|r) (?:you|u|they)|where is (?:it|hole in hub)|where can (?:i|we) find (?:you|them)|how (?:do|can) (?:i|we) get there|saan (?:kayo|po))\b|주소|위치|오시는 길/.test(q)) return 'Directions';
    if (/\b(?:opening hours|business hours|what time .*open|what time .*close|when .*open|when .*close|are you open|closing time)\b|^hours[?.! ]*$|영업시간/.test(q)) return 'Hours';
    if (/\b(?:clubs?|equipment|left[- ]handed|right[- ]handed|what (?:should|do|can) i bring)\b|골프채|장비|왼손잡이/.test(q)) return 'Clubs and equipment';
    const pricing = /\b(?:rates?|pric\w*|costs?|much|magkano|hm|packages?)\b/.test(q);
    if (!pricing && /\b(?:whole[- ]shop|private (?:events?|part(?:y|ies))|rent (?:the )?(?:whole|entire)|corporate (?:event|outing)|team building|birthday)\b|대관|단체 행사/.test(q)) return 'Private events';
    if ((/\b(?:regular|vip)\b/.test(q) && /\b(?:compare|difference|versus|vs|look like|tour|photos?|videos?|pictures?)\b/.test(q)) ||
        /일반.*vip|vip.*일반/.test(q)) return 'Compare Regular and VIP';
    if (/\b(?:how many (?:people|players|guests)|(?:bay|group) capacity|guest limit)\b/.test(q)) return 'Choose a bay';
    if (/\b(?:booking basics|how (?:do|can) (?:i|we) (?:make a|book|reserve)|how to (?:book|reserve)|guest booking|do i need an account|minimum (?:session|duration)|session length)\b|예약 방법|비회원 예약/.test(q)) return 'Booking basics';
    if (!pricing && /\b(?:(?:how|paano) .*simulators?|what (?:is|are) (?:an? |the )?(?:golf )?simulators?|simulated golf|golf simulation|simulator golf|simulator (?:photos?|videos?))\b|^simulator[?.! ]*$|시뮬레이터.*(?:작동|원리)|스크린골프.*(?:뭐|무엇)/.test(q)) return 'Simulator';
    if (/\b(?:first[- ](?:time|visit)|never played|beginner|new to golf|no (?:golf )?experience)\b|처음|초보/.test(q)) return 'First visit';
    if (!pricing && /\b(?:coaching and classes|group (?:classes?|lessons?)|junior (?:golf|lessons?|coaching)|coaching options|private (?:lesson|coaching))\b|그룹 (?:수업|레슨)|주니어 골프/.test(q)) return 'Coaching and classes';
    if (/\b(?:lounge seating|sit (?:and|while)|food|drinks?|desserts?)\b|^the lounge[?.! ]*$|라운지|좌석/.test(q)) return 'The lounge';
    if (/\b(?:photos?|pictures?|videos?|gallery|venue tour|look inside|look like|show me (?:around|inside))\b|사진|영상|갤러리/.test(q)) return 'Venue photos and videos';
    if (/\b(group|spectators?|players?|watching|which bay|choose a bay|people|non-players?)\b/.test(q)) return 'Choose a bay';
    if (/\b(about the venue|about (?:the company|hole in hub)|what is hole in hub|purpose|who are you|company details)\b/.test(q)) return 'About the venue';
    if (/\b(staff|human|agent|support)\b/.test(q)) return 'Staff';
    if (/\b(ratings?|reviews?|stars?)\b/.test(q)) return 'Ratings';
    if (/\b(popular|busiest|favorites?|favourites?|best bay|most booked)\b/.test(q)) return /\bbays?\b/.test(q) ? 'Popular bays' : 'Popular services';
    if (/\b(promo\w*|discounts?|deals?|offers|special offer)\b/.test(q)) return 'Promos';
    if (/\b(bays?|vip|regular)\b/.test(q) && /\b(?:sun|mon|tues|wednes|thurs|fri|satur)day\b|\b\d{4}-\d{2}-\d{2}\b/.test(q)) return 'Check dates';
    if (/\b(avail\w*|avial\w*|vacan\w*|dates?|slots?|free bay|today|tomorrow|book a bay)\b/.test(q)) return 'Check dates';
    if (/\b(pack\w*|bundles?)\b/.test(q)) return 'Packages';
    if (/\b(rates?|prices?|pric\w*|costs?|much|magkano|hm)\b/.test(q)) return 'Rates';
    if (/\b(servi\w*|servce\w*|coaching|lessons?|vip|regular|bays?)\b/.test(q)) return 'Services';
    if (/^(?:hi+|he+y+|hell+o+|hiya|good (?:morning|evening|afternoon|day)|(?:ku|ka)musta|magandang (?:umaga|hapon|gabi)|안녕(?:하세요)?)(?:[ ,]+(?:there|po|everyone|hole in hub))?[!. ?]*$/.test(q)) return 'Greeting';
    if (/^(thanks?\b|thank you\b|salamat\b|awesome[!. ]*$|great[!. ]*$|love (it|this)|nice (place|venue)|you.re (great|helpful))/.test(q)) return 'Thanks';
    return 'Unknown';
}

function bayRequest(text, now = Date.now(), previous = {}) {
    const day = new Date(now + 8 * 3600000);
    const weekday = /\b(sunday|monday|tuesday|wednesday|thursday|friday|saturday)\b/i.exec(text);
    let date = text.match(/\b\d{4}-\d{2}-\d{2}\b/)?.[0] || '';
    if (!date && (/\b(today|tomorrow)\b/i.test(text) || weekday)) {
        const days = ['sunday','monday','tuesday','wednesday','thursday','friday','saturday'];
        let offset = /tomorrow/i.test(text) ? 1 : 0;
        if (weekday) {
            offset = (days.indexOf(weekday[1].toLowerCase()) - day.getUTCDay() + 7) % 7;
            if (!offset && /\bnext\s+/i.test(text)) offset = 7;
        }
        day.setUTCDate(day.getUTCDate() + offset);
        date = day.toISOString().slice(0, 10);
    }
    const clock = text.match(/\b(1[0-2]|0?[1-9])(?::([0-5]\d))?\s*([ap])\.?m\b/i);
    const military = text.match(/\b([01]?\d|2[0-3]):([0-5]\d)\b/);
    const hour = clock ? Number(clock[1]) % 12 + (/p/i.test(clock[3]) ? 12 : 0) : military && Number(military[1]);
    const startTime = hour == null ? '' : String(hour).padStart(2, '0') + ':' + (clock?.[2] || military?.[2] || '00');
    const length = text.match(/\b(\d+(?:\.\d+)?)\s*(hours?|hrs?|minutes?|mins?)\b/i);
    const durationMinutes = length ? Number(length[1]) * (/^h/i.test(length[2]) ? 60 : 1) : previous.durationMinutes ?? 60;
    const service = /\bvip\b/i.test(text) ? 'VIP' : /\bregular\b/i.test(text) ? 'Regular' : previous.service || '';
    return { service, date: date || previous.date || '', startTime: startTime || previous.startTime || '', durationMinutes };
}

function displayDate(date) {
    return new Intl.DateTimeFormat('en-US', { dateStyle: 'full', timeZone: 'UTC' }).format(new Date(date + 'T12:00:00Z'));
}
function displayTime(time) {
    const [hour, minute] = time.split(':');
    return (Number(hour) % 12 || 12) + ':' + minute + (Number(hour) < 12 ? ' AM' : ' PM');
}
if (typeof module !== 'undefined') module.exports = { venueTopic, bayRequest };
if (typeof document !== 'undefined') (() => {
    const chat = document.querySelector('#venue-chat');
    if (!chat) return;
    const get = selector => chat.querySelector(selector);
    const log = get('[role=log]'), options = get('[data-options]'), slots = get('[data-slots]');
    const compose = get('[data-compose]'), input = compose.elements.message;
    const { t, locale } = window.HoleInHubText;
    const starters = [capabilityPrompt, 'Rates', 'Check dates', 'Location & hours', 'Contacts', 'How does the simulator work?'];
    const viewer = get('[data-chat-viewer]'), stage = get('[data-chat-media-stage]');
    const viewerTitle = get('#chat-media-title'), viewerError = get('[data-chat-media-error]');
    let mediaOpener;
    let generation = 0, services = [], lastBooking = null;
    let nextGreeting = 0, nextFallback = 0;
    const tags = new Set();
    const reduced = window.matchMedia('(prefers-reduced-motion: reduce)');
    const typing = get('[data-typing]');
    const timeFormat = new Intl.DateTimeFormat(locale, { hour: 'numeric', minute: '2-digit' });
    const scroll = () => { get('.chat-scroll').scrollTop = get('.chat-scroll').scrollHeight; };
    async function beginReply(question) {
        const turn = generation;
        say(question, true);
        typing.hidden = false;
        scroll();
        if (!reduced.matches) await new Promise(resolve => setTimeout(resolve, 850));
        return turn === generation;
    }
    function say(message, customer = false) {
        typing.hidden = true;
        const bubble = typeof message === 'string' ? document.createElement('p') : message;
        if (typeof message === 'string') bubble.textContent = message;
        bubble.classList.add(customer ? 'chat-question' : 'chat-answer');
        const row = document.createElement('div');
        row.className = 'chat-turn';
        const time = document.createElement('time');
        const now = new Date();
        time.dateTime = now.toISOString();
        time.textContent = timeFormat.format(now);
        const author = document.createElement('span');
        author.className = 'chat-author';
        author.textContent = t(customer ? 'You' : 'Assistant');
        row.append(author, bubble, time);
        log.append(row);
        scroll();
    }
    function choice(title, action, container = options) {
        const button = document.createElement('button');
        button.type = 'button';
        button.textContent = t(title);
        button.onclick = action;
        container.append(button);
    }
    function link(label, href, links) {
        const a = document.createElement('a');
        a.href = href;
        a.textContent = t(label);
        if (!links) {
            const message = log.lastElementChild;
            links = message.querySelector('.chat-links');
            if (!links) {
                links = document.createElement('div');
                links.className = 'chat-links';
                message.insertBefore(links, message.querySelector('time'));
            }
        }
        links.append(a);
        scroll();
        return a;
    }
    function showMedia(attachments) {
        const row = log.lastElementChild;
        const strip = document.createElement('div');
        strip.className = 'chat-media';
        for (const item of attachments) {
            const preview = document.createElement('a');
            preview.href = item.src;
            if (typeof viewer.showModal === 'function') preview.setAttribute('aria-haspopup', 'dialog');
            const image = document.createElement('img');
            image.src = item.poster || item.src;
            image.alt = '';
            image.loading = 'lazy';
            const label = document.createElement('span');
            label.textContent = t(item.title);
            preview.append(image, label);
            preview.addEventListener('click', event => {
                if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey || typeof viewer.showModal !== 'function') return;
                event.preventDefault();
                mediaOpener = preview;
                viewerTitle.textContent = label.textContent;
                viewerError.hidden = true;
                const media = document.createElement(item.poster ? 'video' : 'img');
                if (item.poster) {
                    media.poster = item.poster;
                    media.controls = true;
                    media.playsInline = true;
                    media.preload = 'metadata';
                    media.setAttribute('aria-label', label.textContent);
                } else {
                    media.alt = t(item.alt);
                }
                media.addEventListener('error', () => { viewerError.hidden = false; }, { once: true });
                media.src = item.src;
                stage.replaceChildren(media);
                viewer.showModal();
            });
            strip.append(preview);
        }
        row.insertBefore(strip, row.querySelector('time'));
    }
    viewer.addEventListener('click', event => {
        if (event.target === viewer) viewer.close();
    });
    viewer.addEventListener('close', () => {
        stage.querySelector('video')?.pause();
        stage.replaceChildren();
        mediaOpener?.focus();
    });
    function clearOptions() {
        generation++;
        typing.hidden = true;
        slots.hidden = true;
        options.replaceChildren();
        options.scrollLeft = 0;
    }
    function suggest(prompts) {
        prompts.forEach(prompt => choice(prompt, () => ask(prompt, t(prompt))));
    }
    function menu() {
        clearOptions();
        suggest(starters);
        scroll();
    }
    function details(item) {
        say([item.title, item.rateText && 'Indicative rate: ' + item.rateText, item.summary || item.details].filter(Boolean).join('\n'));
        link('Service details', '/Home/Services');
        link('Booking options', item.actionUrl);
    }
    async function contactReply(topic, question, turn) {
        let page;
        try {
            const response = await fetch('/Home/Contacts', { cache: 'no-store', signal: AbortSignal.timeout(8000) });
            if (response.ok) page = new DOMParser().parseFromString(await response.text(), 'text/html');
        } catch {
            // The public contact page is still available as a link if this request fails.
        }
        if (turn !== generation) return;

        const card = document.createElement('div');
        card.className = 'chat-contact';
        const heading = document.createElement('p');
        card.append(heading);
        const visit = topic === 'Directions' || topic === 'Hours';
        const wants = topic === 'Contacts' ? requestedChannels(question) : [];
        const channels = wants.length ? wants : contactChannels;
        heading.textContent = t(topic === 'Hours' ? 'Opening hours' : visit ? 'Location & hours' : 'Contact Hole In Hub');

        if (topic === 'Directions' || (topic === 'Contacts' && !wants.length)) {
            const address = page?.querySelector('.venue-contact address')?.textContent.trim();
            const href = page?.querySelector('[data-chat-contact="location"]')?.getAttribute('href');
            if (address && href?.startsWith('https://')) link(address, href, card);
        }
        if (visit) {
            const rows = page?.querySelectorAll('.venue-hours dl > div');
            if (rows?.length) {
                const hours = document.createElement('p');
                hours.className = 'chat-contact-hours';
                hours.textContent = [...rows].map(row =>
                    row.querySelector('dt').textContent.trim() + ' · ' + row.querySelector('dd').textContent.trim()
                ).concat(t('PH Manila Time')).join('\n');
                card.append(hours);
            }
        }
        const links = document.createElement('div');
        links.className = 'chat-contact-links';
        let email;
        if (!visit) for (const { key, label } of channels) {
            const anchor = page?.querySelector('[data-chat-contact="' + key + '"]');
            const href = anchor?.getAttribute('href');
            const scheme = key === 'phone' ? 'tel:' : key === 'email' ? 'mailto:' : 'https://';
            if (!href?.startsWith(scheme)) continue;
            link(scheme === 'https://' ? label : anchor.title || href.slice(scheme.length), href, links);
            if (key === 'email') email = href;
        }
        if (links.childElementCount) card.append(links);
        if (card.childElementCount === 1) {
            heading.textContent = t('I couldn’t load the current venue details.');
            link('Open the contact page', '/Home/Contacts', card);
        }
        say(card);
        if (topic === 'Staff' || topic === 'Running late') handoffActions(card, email);
    }
    function handoffActions(card, email) {
        const actions = document.createElement('div');
        actions.className = 'chat-contact-actions';
        const draft = document.createElement('div');
        draft.setAttribute('aria-live', 'polite');
        const transcript = () => ['Topics: ' + [...tags].join(', '), ...[...log.querySelectorAll('p')].map(p =>
            (p.classList.contains('chat-question') ? 'Customer: ' : 'Assistant: ') + p.textContent)].join('\n\n');
        if (email) choice('Draft email with chat', () => {
            const body = encodeURIComponent(transcript());
            draft.replaceChildren();
            if (body.length > 1600) {
                draft.append(t('Save the conversation and attach the file to your email.'), ' ');
                link('Open staff email', email, draft);
            } else {
                link('Review email draft', email + '?subject=Venue%20chat%20enquiry&body=' + body, draft);
            }
        }, actions);
        choice('Save conversation', () => {
            const url = URL.createObjectURL(new Blob([transcript()], { type: 'text/plain' }));
            const a = document.createElement('a');
            a.href = url;
            a.download = 'hole-in-hub-chat.txt';
            a.click();
            setTimeout(() => URL.revokeObjectURL(url), 1000);
        }, actions);
        card.append(actions, draft);
        scroll();
    }
    async function ask(question, display = question) {
        clearOptions();
        const turn = generation;
        if (!await beginReply(display)) return;
        let topic = venueTopic(question);
        const named = services.find(s => s.title.toLowerCase() === question.toLowerCase());
        if (named) topic = 'Services';
        const changes = bayRequest(question);
        if (lastBooking && (topic === 'Unknown' || (topic === 'Services' && !named)) &&
            (changes.date || changes.startTime || /\b\d+\s*(hours?|hrs?|minutes?|mins?)\b/i.test(question) ||
            (changes.service && /^(?:(?:what|how) about )?(?:vip|regular)(?: bays?)?[?.! ]*$/i.test(question)))) topic = 'Check dates';
        if (topic !== 'Check dates') lastBooking = null;
        const answer = venueAnswers[topic];
        const isContact = contactTopics.includes(topic);
        if (!['Menu', 'Restart', 'Capabilities', 'Greeting', 'Thanks', 'Unknown'].includes(topic)) tags.add(topic);
        if (topic === 'Menu') { say(t('Choose a topic.')); menu(); }
        else if (topic === 'Capabilities') {
            say(capabilities.map(line => t(line)).join('\n'));
            suggest(['Check dates', 'Services', 'Booking basics', 'Contact staff']);
        }
        else if (topic === 'Restart') {
            say('Start a fresh conversation?');
            choice('Restart chat', () => { log.replaceChildren(); tags.clear(); services = []; slots.reset(); compose.reset(); menu(); input.focus(); });
        } else if (isContact) {
            if (topic === 'Running late') say('Call the venue now with your booking reference and expected arrival time. Staff can check whether you can still play and how much session time remains.');
            await contactReply(topic, question, turn);
        } else if (topic === 'Pending bookings') {
            say('Pending means staff are reviewing your request. Wait for Confirmed before counting on the session. Ordinary bookings hold capacity immediately. Review time counts during staff coverage: 30 minutes for Regular, 60 for VIP or coaching. At the deadline the hold ends; staff can still approve if they secure capacity again. An undecided request expires at session start. Whole-shop deposits and class packages have separate deadlines.');
            link('My reservations', '/my-reservations');
            link('Find a guest booking', '/guest/reservations/find');
        } else if (topic === 'Lost booking link') {
            say('Booked as a guest? Choose Find a guest booking and enter the email used for the reservation. Enter the emailed code on the verification page to see your bookings. If you booked with an account, sign in and open My reservations.');
            link('Find a guest booking', '/guest/reservations/find');
            link('My reservations', '/my-reservations');
        } else if (topic === 'Choose a bay') {
            say(t(venueAnswers['Compare Regular and VIP'].answer));
            choice('Check Regular availability', () => ask('Regular availability'));
            choice('Check VIP availability', () => ask('VIP availability'));
            choice('Plan multiple bays with staff', () => ask('Contacts'));
        }
        else if (topic === 'Cancel a booking' || topic === 'Reschedule a booking') {
            if (topic === 'Cancel a booking') {
                say('For a Pending or Confirmed ordinary booking, open your booking details and choose “Cancel reservation”. You can cancel without a fee up to and including exactly one hour before your start time. If less than an hour remains, contact staff. For a whole-shop booking, choose “Request cancellation” when available so staff can review the deposit.');
            } else {
                say('Open your confirmed booking and choose “Request schedule change” if available, at least one hour before the original start. Submit your preferred time for staff review. Keep your original time until staff approve the change. If the option is unavailable, contact staff.');
            }
            say('Signed in? Open My reservations below. If you booked as a guest, use your private booking link.');
            link('My reservations', '/my-reservations');
            choice('Contact staff', () => ask('Contacts'));
        } else if (topic === 'About the venue') {
            say('Hole In Hub Golf & Lounge is an indoor golf venue in Quezon City. You can practice, take a lesson, play a round with friends, or book the space for a private event.');
            choice('How does simulator golf work?', () => ask('How does the simulator work?'));
            choice('Get directions', () => ask('Directions'));
        } else if (answer) {
            say(t(answer.answer));
            if (answer.media) showMedia(answer.media);
            answer.links?.forEach(([label, href]) => link(label, href));
            suggest(answer.followUps);
        }
        else if (topic === 'Greeting' || topic === 'Thanks') {
            say(t(topic === 'Greeting' ? greetings[nextGreeting++ % greetings.length] : 'Thank you! What else can I help with?'));
            menu();
        } else if (topic === 'Check dates') {
            lastBooking = bayRequest(question, Date.now(), lastBooking || {});
            if (!lastBooking.service) {
                say('Which bay would you like to check?');
                for (const type of ['Regular', 'VIP']) choice(type, () => ask(type + ' availability', type));
            } else if (!lastBooking.date) {
                say('Which day would you like to visit?');
                slots.hidden = false;
                slots.elements.date.min = bayRequest('today').date;
                slots.elements.date.value = '';
                for (const day of ['Today', 'Tomorrow']) choice(day, () => ask(day));
            } else if (!lastBooking.startTime) {
                say('What time on ' + displayDate(lastBooking.date) + '? Choose or type a start time, such as 3:30 PM.');
                const response = await fetch('/Reservations/BayDay?' + new URLSearchParams({ date: lastBooking.date, service: lastBooking.service })).catch(() => null);
                const times = response?.ok ? await response.json().catch(() => ({})) : {};
                if (turn !== generation) return;
                for (const minute of Object.keys(times).map(Number).sort((a,b) => a-b)) {
                    if (minute + lastBooking.durationMinutes > 1440) continue;
                    const value = String(Math.floor(minute / 60)).padStart(2,'0') + ':' + String(minute % 60).padStart(2,'0');
                    if (new Date(lastBooking.date + 'T' + value + ':00+08:00') <= new Date()) continue;
                    choice(displayTime(value), () => ask(displayTime(value)));
                }
            } else await checkBays(new URLSearchParams(lastBooking), turn);
        } else if (topic.startsWith('Popular ')) {
            const response = await fetch('/Home/ChatPopular').catch(() => null);
            const ranks = response?.ok ? await response.json().catch(() => null) : null;
            if (turn !== generation) return;
            const kind = topic === 'Popular bays' ? 'bays' : 'services';
            const names = ranks?.[kind];
            say(!names ? 'I couldn’t load the booking rankings right now.' : names.length
                ? 'Most booked among current ' + kind + ': ' + names.join(', ') + '. Based on completed visits in the last 30 days.'
                : 'There are no completed visits for current ' + kind + ' in the last 30 days to rank yet.');
            choice('See services', () => ask('Services'));
            choice('Check dates', () => ask('Check dates'));
        } else if (topic === 'Ratings') {
            say('The venue hasn’t published a verified guest rating in its catalog. You can ask staff about guest feedback.');
            choice('Contact the venue', () => ask('Contacts'));
        } else if (['Services', 'Rates', 'Packages', 'Promos'].includes(topic)) {
            try {
                const response = await fetch('/Home/ChatServices', { cache: 'no-store' });
                if (!response.ok) throw new Error();
                const items = await response.json();
                if (turn !== generation) return;
                services = items;
                const filter = topic === 'Packages' ? /package|bundle|\d+\s*sessions/i : topic === 'Promos' ? /\b(promo\w*|discount|special offer)\b/i : null;
                let matches = items.filter(s => !filter || filter.test([s.title,s.summary,s.rateText,s.details].join(' ')));
                const exact = matches.find(s => question.toLowerCase().includes(s.title.toLowerCase()));
                const kind = question.match(/\b(vip|regular|coaching|junior)\b/i);
                if (kind) matches = matches.filter(s => s.title.toLowerCase().includes(kind[0].toLowerCase()));
                if (exact || matches.length === 1) details(exact || matches[0]);
                else if (matches.length) {
                    say((topic === 'Packages' ? 'Current packages' : topic === 'Promos' ? 'Published promotions' : 'Our services') + '\n' +
                        matches.map(s => '• ' + s.title + (topic === 'Rates' && s.rateText ? ' — ' + s.rateText : '')).join('\n'));
                    matches.slice(0, 2).forEach(item => choice(item.title, () => ask(item.title)));
                    if (matches.length > 2) link('Browse services', '/Home/Services');
                } else {
                    say(topic === 'Promos' ? 'There are no promotions listed in the current service catalog.' : topic === 'Packages' ? 'There are no matching packages listed right now.' : 'There are no matching services listed right now.');
                    link('Browse services', '/Home/Services');
                }
            } catch {
                if (turn === generation) say('The service catalog is unavailable right now. Try again or contact staff.');
            }
        } else {
            say(t(fallbacks[nextFallback++ % fallbacks.length]));
            suggest([capabilityPrompt, 'Contact staff', ...starters.slice(1)]);
        }
        if (turn === generation && !options.children.length && slots.hidden && topic !== 'Check dates' && !isContact) {
            choice('Check dates', () => ask('Check dates'));
            choice('Services', () => ask('Services'));
        }
        scroll();
    }
    slots.onsubmit = async event => {
        event.preventDefault();
        const date = slots.elements.date.value;
        await ask(date, displayDate(date));
    };
    async function checkBays(params, turn) {
        try {
            const [response, quote] = await Promise.all([
                fetch('/Reservations/CheckAvailability?' + params, { cache: 'no-store' }),
                fetch('/Reservations/RentalQuote?' + params, { cache: 'no-store' })
                    .then(r => r.ok ? r.json() : null).catch(() => null)
            ]);
            const result = await response.json();
            if (turn !== generation) return;
            if (response.status === 400 && result.message) say(result.message);
            else {
                if (!response.ok) throw new Error();
                const names = result.filter(b => b.available).map(b => b.resource.name);
                const session = params.get('service') + ' · ' + displayDate(params.get('date')) + ' at ' + displayTime(params.get('startTime')) + ' · ' + params.get('durationMinutes') + ' min';
                const rate = Number.isFinite(quote?.rentalTotal) ? new Intl.NumberFormat('en-PH', { style: 'currency', currency: quote.currency, maximumFractionDigits: 2, minimumFractionDigits: 0 }).format(quote.rentalTotal) + ' per bay for this session.' : 'I couldn’t confirm the rate.';
                say((names.length ? 'Available: ' + names.join(', ') : 'No bays available') + '\n' + session + '\n' + rate);
                if (names.length) link('Request a booking', '/Reservations/Create?' + params);
            }
        } catch {
            if (turn !== generation) return;
            say('I couldn’t check live availability. Try again or contact staff.');
        }
        choice('Check another time', () => { lastBooking.startTime = ''; ask('Check dates', 'Check another time'); });
        scroll();
    }
    compose.onsubmit = event => {
        event.preventDefault();
        const text = input.value.trim();
        if (text) { input.value = ''; ask(text); }
    };
    const panel = get('.chat-panel'), launcher = get('summary');
    let expanded = false;
    function setOpen(open, restoreFocus = true) {
        expanded = open;
        if (open) chat.open = true;
        else if (restoreFocus) launcher.focus();
        const finish = () => {
            chat.open = expanded;
            panel.style.removeProperty('transform');
            panel.style.removeProperty('opacity');
        };
        const gsap = window.gsap;
        const moving = gsap?.isTweening(panel);
        gsap?.killTweensOf(panel);
        if (reduced.matches || !gsap) { finish(); return; }
        if (open && !moving) gsap.set(panel, { scale: .9, y: 9, opacity: 0 });
        gsap.to(panel, { scale: open ? 1 : .9, y: open ? 0 : 9, opacity: open ? 1 : 0,
            duration: open ? .25 : .15, ease: open ? 'back.out(1.1)' : 'power2.in', onComplete: finish });
    }
    launcher.onclick = event => { event.preventDefault(); setOpen(!expanded); };
    document.addEventListener('click', event => {
        if (expanded && !event.composedPath().includes(chat)) setOpen(false, false);
    }, true);
    get('[data-close]').onclick = () => setOpen(false);
    chat.addEventListener('keydown', event => {
        if (event.key === 'Escape' && expanded && !viewer.open) setOpen(false);
    });
    reduced.addEventListener('change', () => {
        if (reduced.matches && window.gsap?.isTweening(panel)) setOpen(expanded);
    });
    compose.hidden = false;
    menu();
})();
