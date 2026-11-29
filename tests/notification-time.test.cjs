const { test } = require('node:test');
const assert = require('node:assert/strict');
const age = require('../HoleInHub.Web/wwwroot/js/notification-time.js');
test('notification ages use elapsed minutes, hours, days and weeks at their boundaries', () => {
    const now = Date.parse('2026-11-25T12:00:00Z');
    for (const [seconds, expected] of [[0,'now'],[59,'now'],[60,'1m ago'],[1500,'25m ago'],[3600,'1h ago'],[86400,'1d ago'],[604800,'1w ago'],[1209600,'2w ago']]) {
        assert.equal(age(new Date(now-seconds*1000).toISOString(),now),expected);
    }
    assert.equal(age(new Date(now+60000).toISOString(),now),'now');
    assert.equal(age('invalid',now),'');
    assert.match(age(new Date(now-1500000).toISOString(),now,'ko'),/25/);
});
