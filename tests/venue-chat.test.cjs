const test = require('node:test');
const assert = require('node:assert/strict');
const { venueTopic } = require('../HoleInHub.Web/wwwroot/js/venue-chat.js');
test('customer phrasing routes to grounded answers or fallback', () => {
    for (const [question, expected] of [
        ['hi, any avialable VIP bays tomorrow?', 'Check dates'], ['hm regular bay?', 'Rates'],
        ['got promos?', 'Promos'], ['popular bays?', 'Popular bays'], ['servces?', 'Services'],
        ['package rates?', 'Packages'], ['hellooo!', 'Greeting'], ['thanks!', 'Thanks'],
        ['pending VIP booking tomorrow', 'Pending bookings'], ['we have four players and three watching', 'Choose a bay'],
        ['lost my booking email', 'Lost booking link'], ['running late, who can I call?', 'Running late'],
        ['cancel my VIP bay tomorrow', 'Cancel a booking'], ['whole-shop cancellation fee?', 'Cancel a booking'],
        ['can I move my booking to Friday?', 'Reschedule a booking'], ['reschedule a booking', 'Reschedule a booking'],
        ['what is Hole In Hub?', 'About the venue'], ['what is simulated golf?', 'Simulator'],
        ['what is your phone number?', 'Contacts'], ['Instagram?', 'Contacts'],
        ['where are you located?', 'Directions'], ['whats their locations', 'Directions'], ['Location & hours', 'Directions'],
        ['whats ther fb', 'Contacts'], ['where can i find your FB link?', 'Contacts'], ['whats your ig', 'Contacts'],
        ['what is their Tik Tok?', 'Contacts'], ['do you have a Grab link?', 'Contacts'], ['grab a bay tomorrow', 'Check dates'],
        ['what is the email address?', 'Contacts'], ['인스타 알려주세요', 'Contacts'], ['are you open tomorrow?', 'Hours'],
        ['any open VIP bays tomorrow?', 'Check dates'], ['talk to a human', 'Staff'], ['can you refund my card?', 'Unknown'],
        ['How does the simulator work? Show me a video.', 'Simulator'], ['Paano gumagana ang simulator?', 'Simulator'],
        ['시뮬레이터는 어떻게 작동하나요?', 'Simulator'], ['I have never played golf', 'First visit'],
        ['Can I borrow left-handed clubs?', 'Clubs and equipment'], ['What is the difference between regular and VIP?', 'Compare Regular and VIP'],
        ['What does a VIP bay look like?', 'Compare Regular and VIP'], ['Do you have group lessons?', 'Coaching and classes'],
        ['What are your junior coaching rates?', 'Rates'], ['Can we see the lounge seating?', 'The lounge'],
        ['Can we book a private event for a group?', 'Private events'], ['Show me some photos of the venue', 'Venue photos and videos'],
        ['How do I book a simulator?', 'Booking basics'], ['How many people can play in a simulator?', 'Choose a bay'],
        ['Hours', 'Hours'], ['simulator rates', 'Rates'], ['regular simulator availability', 'Check dates'],
        ['What can you do?', 'Capabilities'], ['Hi, what are you capable of?', 'Capabilities'],
        ['tell me what youre capable of', 'Capabilities'], ['What questions can you answer?', 'Capabilities'],
        ['Hey there!', 'Greeting'], ['Good morning po!', 'Greeting'], ['안녕하세요!', 'Greeting'],
        ['Hello, how do I book a simulator?', 'Booking basics'], ['Is my booking confirmed?', 'Booking status'],
        ['Where can I check my reservation?', 'Booking status'], ['How much is the whole-shop deposit?', 'Whole-shop deposits'],
        ['Can you refund my deposit?', 'Unknown']
    ]) assert.equal(venueTopic(question), expected, question);
});
test('bay questions resolve in Manila across midnight and year boundaries', () => {
    const { bayRequest } = require('../HoleInHub.Web/wwwroot/js/venue-chat.js');
    const now = Date.parse('2026-12-30T17:01:00Z');
    assert.deepEqual(bayRequest('any VIP bay available tomorrow at 3pm?', now),
        { service: 'VIP', date: '2027-01-01', startTime: '15:00', durationMinutes: 60 });
    assert.deepEqual(bayRequest('regular available Friday at 15:30 for 2 hours?', now),
        { service: 'Regular', date: '2027-01-01', startTime: '15:30', durationMinutes: 120 });
    assert.equal(bayRequest('any VIP available today?', now).startTime, '');
    assert.equal(bayRequest('VIP at 12am?', now).startTime, '00:00');
    assert.equal(venueTopic('show me the menu'), 'Menu');
    assert.equal(venueTopic('start over'), 'Restart');
});
test('follow-ups preserve the other details and common inquiries route correctly', () => {
    const { bayRequest } = require('../HoleInHub.Web/wwwroot/js/venue-chat.js');
    const now = Date.parse('2026-11-27T08:00:00Z');
    const first = bayRequest('VIP tomorrow at 3pm for 2 hours', now);
    const later = bayRequest('what about 4pm?', now, first);
    assert.deepEqual(later, { ...first, startTime: '16:00' });
    assert.deepEqual(bayRequest('how about regular bays?', now, later), { ...later, service: 'Regular' });
    for (const [q, topic] of [['whats services you offer','Services'], ['packaes','Packages'], ['popular service','Popular services'], ['ratings','Ratings']])
        assert.equal(venueTopic(q), topic);
});
