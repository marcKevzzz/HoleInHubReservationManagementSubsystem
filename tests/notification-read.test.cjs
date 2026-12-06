const {test}=require('node:test');
const assert=require('node:assert/strict');
const vm=require('node:vm'),fs=require('node:fs');
function setup(observe=true){
 const events={},timers=new Map(),requests=[],updates=[],observed=[];let intersect,clock=0,nextTimer=0;
 const row={dataset:{unreadId:'notice-1',activityTicks:'638900000000000000'},removed:false,isConnected:true,
  querySelector:()=>({remove(){row.removed=true;}}),removeAttribute(){delete row.dataset.unreadId;}};
 const document={hidden:false,querySelector:()=>({action:'/staff/notifications/read-visible',elements:{__RequestVerificationToken:{value:'csrf'}}}),
  querySelectorAll:()=>[row],addEventListener:(type,handler)=>events[type]=handler,dispatchEvent:event=>updates.push(event.detail)};
 class Observer{constructor(callback){intersect=callback;}observe(row){observed.push(row);}unobserve(){}disconnect(){}}
 vm.runInNewContext(fs.readFileSync(require.resolve('../HoleInHub.Web/wwwroot/js/notification-read.js'),'utf8'),{
  document,window:{IntersectionObserver:observe?Observer:undefined},IntersectionObserver:Observer,
  setTimeout:(fn,delay)=>{const id=++nextTimer;timers.set(id,{fn,at:clock+delay});return id;},clearTimeout:id=>timers.delete(id),URLSearchParams,AbortSignal,
  CustomEvent:class{constructor(type,options){this.type=type;this.detail=options.detail;}},
  fetch:async(url,options)=>{requests.push({url,body:options.body});return{ok:true,json:async()=>({unread:0})};}
 });
 return{row,document,events,requests,updates,observed,visible:ratio=>intersect([{target:row,intersectionRatio:ratio}]),
  advance:async milliseconds=>{clock+=milliseconds;for(const [id,timer] of [...timers])if(timer.at<=clock){timers.delete(id);timer.fn();}await new Promise(resolve=>setImmediate(resolve));}};
}
test('visible notifications wait five seconds before publishing the remaining badge count',async()=>{
 const ui=setup();ui.visible(0);await ui.advance(5000);assert.equal(ui.requests.length,0);
 ui.visible(.01);await ui.advance(4999);assert.equal(ui.requests.length,0);
 await ui.advance(1);assert.equal(ui.requests.length,1);assert.equal(ui.row.removed,true);
 assert.equal(ui.row.dataset.unreadId,undefined);assert.equal(ui.updates[0],0);
 assert.equal(ui.requests[0].body.get('rows[0].Id'),'notice-1');
});
test('hidden pages wait until visible before acknowledging notifications',async()=>{
 const ui=setup();ui.visible(1);await ui.advance(4000);
 ui.document.hidden=true;ui.events.visibilitychange();await ui.advance(5000);assert.equal(ui.requests.length,0);
 ui.document.hidden=false;ui.events.visibilitychange();await ui.advance(4999);assert.equal(ui.requests.length,0);
 await ui.advance(1);assert.equal(ui.requests.length,1);
});
test('clicks acknowledge a notification even without IntersectionObserver',async()=>{
 const ui=setup(false);ui.events.click({target:{closest:selector=>selector.startsWith('[data-unread-id]')?ui.row:null}});await ui.advance(0);
 assert.equal(ui.requests.length,1);assert.equal(ui.updates[0],0);
});

test('scrolling past a notification cancels its timer and returning starts a new five seconds',async()=>{
 const ui=setup();ui.visible(1);await ui.advance(4000);ui.visible(0);
 await ui.advance(5000);assert.equal(ui.requests.length,0);
 ui.visible(1);await ui.advance(4999);assert.equal(ui.requests.length,0);
 await ui.advance(1);assert.equal(ui.requests.length,1);
});

test('clicking during the delay saves immediately without a duplicate delayed request',async()=>{
 const ui=setup();ui.visible(1);await ui.advance(1000);
 ui.events.click({target:{closest:selector=>selector.startsWith('[data-unread-id]')?ui.row:null}});await ui.advance(0);
 assert.equal(ui.requests.length,1);
 await ui.advance(5000);assert.equal(ui.requests.length,1);
});

test('replacing the inbox restarts the dwell timer for the rendered rows',async()=>{
 const ui=setup();ui.visible(1);await ui.advance(4000);
 ui.events['notifications:updated']();assert.equal(ui.observed.length,2);
 ui.visible(1);await ui.advance(4999);assert.equal(ui.requests.length,0);
 await ui.advance(1);assert.equal(ui.requests.length,1);
});

test('opening notification options does not immediately mark the message read',async()=>{const ui=setup();ui.events.focusin({target:{closest:()=>({})}});ui.events.click({target:{closest:()=>({})}});await ui.advance(0);assert.equal(ui.requests.length,0);assert.equal(ui.row.removed,false);});
