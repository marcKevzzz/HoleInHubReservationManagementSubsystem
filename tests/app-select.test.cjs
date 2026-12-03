const {test}=require('node:test'), assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),path=require('node:path');
class Node {
 constructor(){this.children=[];this.events={};this.attrs={};this.dataset={};this.style={};this.classList={add(){}};this.disabled=false;this.hidden=false;this.tabIndex=0;}
 setAttribute(k,v){this.attrs[k]=v;} getAttribute(k){return this.attrs[k]||null;} hasAttribute(k){return k in this.attrs;}
 append(...nodes){this.children.push(...nodes);} replaceChildren(...nodes){this.children=nodes;} after(node){this.nextElementSibling=node;}
 addEventListener(k,fn){this.events[k]=fn;} dispatchEvent(e){this.events[e.type]?.(e);} focus(){this.focused=true;} contains(node){return this.children.includes(node);}
 getBoundingClientRect(){return {left:10,right:110,top:20,bottom:64,width:100};}
 querySelectorAll(){return [];} matches(){return false;}
}
function setup(flag=false, visualViewport){const select=new Node();select.tagName='SELECT';select.name='Role';select.labels=[{textContent:'Role'}];select.options=[{textContent:'Staff'},{textContent:'Manager'}];if(flag)select.options[0].dataset={flag:'/media/flags/ph.svg',selectedLabel:'+63'};select.selectedIndex=0;const observers=[];const doc={body:new Node(),querySelectorAll:()=>[select],addEventListener(){},createElement:()=>new Node(),createTextNode:text=>({textContent:text})};vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../HoleInHub.Web/wwwroot/js/app-select.js'),'utf8'),{document:doc,window:{visualViewport,addEventListener(){},matchMedia:()=>({matches:true})},innerWidth:800,innerHeight:600,MutationObserver:class{constructor(fn){observers.push(fn);}observe(){}},Event:class{constructor(type){this.type=type;}},requestAnimationFrame:fn=>fn(),setTimeout,clearTimeout});return{select,wrapper:select.nextElementSibling,observers};}
test('shared dropdown selects by keyboard and keeps native form state',()=>{const{select,wrapper}=setup(),trigger=wrapper.children[0];trigger.events.click();assert.equal(wrapper.dataset.open,'true');wrapper.events.keydown({key:'ArrowDown',preventDefault(){}});wrapper.events.keydown({key:'Enter',preventDefault(){}});assert.equal(select.selectedIndex,1);assert.equal(trigger.children[0].textContent,'Manager');assert.equal(wrapper.dataset.open,'false');assert.equal(wrapper.children[1].children[1].attrs['aria-selected'],'true');});
test('shared dropdown follows disabled changes and required-field feedback',()=>{const{select,wrapper,observers}=setup();select.disabled=true;observers[0]();assert.equal(wrapper.children[0].disabled,true);select.disabled=false;observers[0]();select.events.invalid({preventDefault(){}});assert.equal(wrapper.children[0].attrs['aria-invalid'],'true');assert.equal(wrapper.children[0].focused,true);});

test('country flags use local images and compact dialing codes while retaining accessible country names',()=>{const{wrapper}=setup(true),trigger=wrapper.children[0],label=trigger.children[0];assert.equal(label.children[0].src,'/media/flags/ph.svg');assert.equal(label.children[0].alt,'');assert.equal(label.children[1].textContent,'+63');assert.equal(trigger.attrs['aria-label'],'Role: Staff');});

test('country menu choices also show only the flag and dialing code with accessible country names',()=>{const{wrapper}=setup(true),choice=wrapper.children[1].children[0];assert.equal(choice.children[0].src,'/media/flags/ph.svg');assert.equal(choice.children[1].textContent,'+63');assert.equal(choice.attrs['aria-label'],'Staff');});

test('open options stay within the visible viewport when the phone keyboard resizes it', () => {
    const listeners = {};
    const viewport = { width: 375, height: 640, offsetTop: 0, offsetLeft: 0,
        addEventListener(name, listener) { listeners[name] = listener; } };
    const { wrapper } = setup(false, viewport);
    const [trigger, menu] = wrapper.children;
    trigger.getBoundingClientRect = () => ({ left: 240, top: 200, bottom: 244, width: 120 });
    menu.scrollHeight = 240;
    trigger.events.click();
    assert.equal(menu.style.top, '248px');

    Object.assign(viewport, { height: 210, offsetTop: 48, width: 320 });
    listeners.resize();
    assert.equal(menu.style.left, '192px');
    assert.equal(menu.style.top, '56px');
    assert.equal(menu.style.maxHeight, '140px');
});
