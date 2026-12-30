/* 시안 공통 스크립트: 제목 표시줄, 단계 목록, 아이콘, 진행 링을 채우고 배치 검사 결과를 남긴다. */
(function(){
 var G={back:'E72B',check:'E73E',chev:'E70D',chevR:'E76C',link:'E8A7',globe:'E774',history:'E81C',settings:'E713',refresh:'E72C',download:'E896',upload:'E898',
 folder:'E8B7',file:'E8A5',info:'E946',ok:'E930',warn:'E7BA',err:'EA39',close:'E8BB',min:'E921',usb:'E88E',phone:'E8EA',lock:'E72E',unlock:'E785',tools:'E90F',play:'E768',stop:'E71A',search:'E721',copy:'E8C8',delete:'E74D',more:'E712',sim:'E870',shield:'EA18',app:'E71D',code:'E943',save:'E74E',export:'EDE1',filter:'E71C',calendar:'E787',open:'E8E5',list:'EA37',sync:'E895',cancel:'E711',dash:'E949',flag:'E7C1',clock:'E823',pc:'E7F4',question:'E897'};
 function glyph(n){return String.fromCharCode(parseInt(G[n]||n,16))}
 document.querySelectorAll('i[data-i]').forEach(function(e){e.classList.add('ic');e.textContent=glyph(e.dataset.i)});
 document.querySelectorAll('.ring').forEach(function(e){var s=e.dataset.size;if(s){e.style.width=s+'px';e.style.height=s+'px'}
  e.innerHTML='<svg viewBox="0 0 16 16"><path d="M8 1.5a6.5 6.5 0 1 1-6.13 4.33" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/></svg>';if(!e.style.color)e.style.color='var(--accent)'});
 document.querySelectorAll('.box.on').forEach(function(e){if(!e.innerHTML)e.innerHTML='<i class="ic">'+glyph('check')+'</i>'});
 document.querySelectorAll('.box.mix').forEach(function(e){if(!e.innerHTML)e.innerHTML='<i class="ic">'+glyph('dash')+'</i>'});
 document.querySelectorAll('.combo').forEach(function(e){if(!e.querySelector('i'))e.insertAdjacentHTML('beforeend','<i class="ic">'+glyph('chev')+'</i>')});
 var w=document.querySelector('.win');
 if(w&&!w.querySelector('.titlebar'))w.insertAdjacentHTML('afterbegin','<div class="titlebar"><span class="cap">SONY VoLTE Patch Tools</span><span class="cb min"><i class="ic">'+glyph('min')+'</i></span><span class="cb close"><i class="ic">'+glyph('close')+'</i></span></div>'+(w.dataset.page?'<div class="pagetitle">'+w.dataset.page+'</div>':''));
 // 단계 목록: data-step="현재(1~5, 0=없음)" data-done="1,2" data-locked(실행 중 비활성). 건너뛴 단계는 진행 전과 같게 그린다
 if(w&&w.dataset.step!=null){var n=['부트로더 언락','루팅','EFS 패치','언루팅','부트로더 락'],d=(w.dataset.done||'').split(',');
  var h='<div class="panel steps">';n.forEach(function(t,i){var c=''+(i+1),done=d.indexOf(c)>=0,cur=w.dataset.step===c;
   h+='<div class="stepitem'+(cur?' cur':'')+(done?' done':'')+(w.dataset.locked!=null&&!cur?' off':'')+'"><span class="num">'+(done?'<i class="ic">'+glyph('check')+'</i>':c)+'</span><span>'+t+'</span></div>'});
  (w.querySelector('.pagetitle')||w.querySelector('.titlebar')).insertAdjacentHTML('afterend',h+'</div>')}
 if(/[?&]dark/.test(location.search))document.body.classList.add('dark');
 // 배치 검사
 function lint(){var out=[],W=w.getBoundingClientRect(),leaf=[];
  function name(e){return e.tagName.toLowerCase()+(e.className&&typeof e.className==='string'?'.'+e.className.trim().split(/\s+/).join('.'):'')+' "'+(e.textContent||'').trim().slice(0,30)+'"'}
  w.querySelectorAll('*').forEach(function(e){if(e.closest('svg')||e.closest('[data-lint=ignore]'))return;var s=getComputedStyle(e),r=e.getBoundingClientRect();if(!r.width||!r.height||s.visibility==='hidden')return;
   if(r.left<W.left-1||r.top<W.top-1||r.right>W.right+1||r.bottom>W.bottom+1)out.push('창 밖: '+name(e));
   var clip=s.overflow!=='visible'||s.textOverflow==='ellipsis';
   if(clip&&(e.scrollWidth>e.clientWidth+1||e.scrollHeight>e.clientHeight+1)&&!e.closest('[data-scroll]'))out.push('잘림: '+name(e)+' '+e.scrollWidth+'x'+e.scrollHeight+' > '+e.clientWidth+'x'+e.clientHeight);
   if(!clip&&(s.display!=='inline')&&e.scrollWidth>e.clientWidth+1)out.push('가로 넘침: '+name(e));
   var own=[].some.call(e.childNodes,function(c){return c.nodeType===3&&c.textContent.trim()});
   if(own){var g=document.createRange();[].forEach.call(e.childNodes,function(c){if(c.nodeType===3&&c.textContent.trim()){g.selectNodeContents(c);[].forEach.call(g.getClientRects(),function(q){leaf.push({e:e,r:q})})}})}});
  for(var i=0;i<leaf.length;i++){var a=leaf[i];var box=a.e.closest('.dialog,.panel,.card,.selcard,.status,.infobar,.log,.btn,.flyout');if(box){var b=box.getBoundingClientRect();if(a.r.left<b.left-1||a.r.right>b.right+1||a.r.top<b.top-1||a.r.bottom>b.bottom+1)out.push('상자 밖 글자: '+name(a.e))}
   for(var j=i+1;j<leaf.length;j++){var c=leaf[j];if(a.e===c.e||a.e.contains(c.e)||c.e.contains(a.e))continue;if(!!a.e.closest('.dialog,.flyout')!==!!c.e.closest('.dialog,.flyout'))continue;var ow=Math.min(a.r.right,c.r.right)-Math.max(a.r.left,c.r.left),oh=Math.min(a.r.bottom,c.r.bottom)-Math.max(a.r.top,c.r.top);if(ow>2&&oh>4)out.push('글자 겹침: '+name(a.e)+' / '+name(c.e))}}
  var p=document.createElement('script');p.type='application/json';p.id='lint';p.textContent=JSON.stringify(out.filter(function(x,i){return out.indexOf(x)===i}));document.head.appendChild(p)}
 (document.fonts&&document.fonts.ready?document.fonts.ready:Promise.resolve()).then(lint);
})();
