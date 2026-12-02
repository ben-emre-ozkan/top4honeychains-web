// Field-test guide: act rail and jump list, progress per step, copy buttons, the accounts drawer, larger text, a timer and the
// tester's own lot number written into the steps. State stays in this browser only (localStorage, per guide file).
(function(){
  var KEY=document.documentElement.getAttribute('data-key')||'top4-saha-testi';
  var state={}; try{ state=JSON.parse(localStorage.getItem(KEY)||'{}')||{}; }catch(e){ state={}; }
  function save(){ try{ localStorage.setItem(KEY, JSON.stringify(state)); }catch(e){} }
  var $$=function(s){ return [].slice.call(document.querySelectorAll(s)); };

  // the lot number the tester notes after the delivery
  var lotInputs=$$('.lot-input');
  function paintLot(){
    var v=(state.lot||'').replace(/[^0-9]/g,'');
    $$('.lot').forEach(function(el){ el.textContent='#'+(v||'…'); });
    $$('.lotn').forEach(function(el){ el.textContent=v||'…'; });
    lotInputs.forEach(function(i){ if(i.value!==v) i.value=v; });
  }
  lotInputs.forEach(function(i){ i.addEventListener('input',function(){ state.lot=i.value.replace(/[^0-9]/g,''); save(); paintLot(); }); });
  paintLot();

  var sections=$$('[data-act]');
  var rail=document.getElementById('railList'), jump=document.getElementById('jump');
  sections.forEach(function(s){
    var min=s.getAttribute('data-min'), li=document.createElement('li'), a=document.createElement('a');
    a.href='#'+s.id;
    if(min==='ref') li.className='ref';
    var t=document.createElement('span'); t.textContent=s.getAttribute('data-act');
    var m=document.createElement('small'); m.textContent=(min==='ref'?'bak':min+' dk');
    a.appendChild(t); a.appendChild(m); li.appendChild(a); rail.appendChild(li);
    var o=document.createElement('option'); o.value=s.id; o.textContent=s.getAttribute('data-act')+(min==='ref'?'':' · '+min+' dk'); jump.appendChild(o);
  });
  jump.addEventListener('change',function(){ var el=document.getElementById(jump.value); if(el) el.scrollIntoView({block:'start'}); });

  var full=0;
  sections.forEach(function(s){ var n=parseInt(s.getAttribute('data-min'),10); if(!isNaN(n)) full+=n; });
  var total=document.getElementById('total'); if(total) total.textContent='Süre: yaklaşık '+full+' dakika.';

  var prog=document.getElementById('progress');
  function paint(){
    var steps=$$('.step'); var done=0;
    steps.forEach(function(s){ var c=s.querySelector('input[type=checkbox]'); var d=!!(c&&c.checked); s.classList.toggle('done',d); if(d) done++; });
    prog.textContent=done+' / '+steps.length+' adım';
  }
  $$('.chk input[type=checkbox]').forEach(function(b){
    if(state['c:'+b.id]) b.checked=true;
    b.addEventListener('change',function(){ state['c:'+b.id]=b.checked; save(); paint(); });
  });

  document.addEventListener('click',function(ev){
    var btn=ev.target.closest('.copy'); if(!btn) return;
    var text=btn.getAttribute('data-copy');
    if(!text||text==='…') return;
    function ok(){ var old=btn.textContent; btn.textContent='Kopyalandı'; btn.classList.add('ok'); setTimeout(function(){ btn.textContent=old; btn.classList.remove('ok'); },1200); }
    function fallback(){ var ta=document.createElement('textarea'); ta.value=text; ta.setAttribute('readonly',''); ta.style.position='fixed'; ta.style.opacity='0'; document.body.appendChild(ta); ta.select(); try{ document.execCommand('copy'); ok(); }catch(e){} document.body.removeChild(ta); }
    try{ if(navigator.clipboard && navigator.clipboard.writeText){ navigator.clipboard.writeText(text).then(ok,fallback); } else { fallback(); } }catch(e){ fallback(); }
  });

  var drawer=document.getElementById('drawer'), bL=document.getElementById('bLogins');
  function setDrawer(open){ drawer.hidden=!open; bL.setAttribute('aria-expanded',String(open)); }
  bL.addEventListener('click',function(){ setDrawer(drawer.hidden); });
  document.getElementById('bClose').addEventListener('click',function(){ setDrawer(false); bL.focus(); });
  document.addEventListener('keydown',function(e){ if(e.key==='Escape' && !drawer.hidden) setDrawer(false); });

  var bar=document.querySelector('.bar');
  function measure(){ document.documentElement.style.setProperty('--barH', bar.offsetHeight+'px'); }
  measure(); window.addEventListener('resize', measure);
  try{ if('ResizeObserver' in window) new ResizeObserver(measure).observe(bar); }catch(e){}
  try{ if(document.fonts && document.fonts.ready) document.fonts.ready.then(measure); }catch(e){}

  var bB=document.getElementById('bBig');
  function apply(){ document.documentElement.classList.toggle('big',!!state.big); bB.setAttribute('aria-pressed',String(!!state.big)); measure(); paint(); }
  bB.addEventListener('click',function(){ state.big=!state.big; save(); apply(); });

  var tEl=document.getElementById('timer'), tStart=document.getElementById('tStart'), tReset=document.getElementById('tReset');
  function fmt(ms){ var s=Math.max(0,Math.floor(ms/1000)), h=Math.floor(s/3600), m=Math.floor((s%3600)/60), x=s%60; return (h?h+':':'')+String(m).padStart(2,'0')+':'+String(x).padStart(2,'0'); }
  function tick(){ var acc=state.acc||0; if(state.run) acc+=Date.now()-state.run; tEl.textContent=fmt(acc); }
  function label(){ tStart.textContent=state.run?'Duraklat':(state.acc?'Devam':'Başlat'); }
  tStart.addEventListener('click',function(){ if(state.run){ state.acc=(state.acc||0)+Date.now()-state.run; state.run=0; } else { state.run=Date.now(); } save(); label(); tick(); });
  tReset.addEventListener('click',function(){ state.run=0; state.acc=0; save(); label(); tick(); });
  setInterval(tick,1000); label(); tick();

  apply();
})();
