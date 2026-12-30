// 화면 모음 HTML 생성기: 하위 메뉴(페이지) 하나를 HTML 한 장으로 만들고 사이드바, 필터, 전체 검색, 섹션, 단축키를 제공한다.
// 사용: node tools/build-gallery.cjs                      -> <galleryRoot>/<버전>/화면 모음
//       node tools/build-gallery.cjs --compare <이전 화면 폴더> [--changes <변경 목록.json>] [--only <ID>...] [--out <폴더>]
//   비교 모드는 <이전 화면 폴더>의 상위에 "비교 화면 모음"을 만든다. 임시 자료이므로 게시 뒤 삭제한다.
// 입력: project.json, screens/screens.json, screens/sections.json
const fs = require('fs'), p = require('path'), crypto = require('crypto');
const root = p.dirname(__dirname);
const argv = process.argv.slice(2);
const val = n => { const i = argv.indexOf(n); return i < 0 ? null : (argv[i + 1] || ''); };
const only = [];
for (let i = argv.indexOf('--only') + 1; i > 0 && i < argv.length && !argv[i].startsWith('--'); i++) only.push(argv[i]);
const readJson = f => JSON.parse(fs.readFileSync(f, 'utf8'));
const project = readJson(p.join(root, 'project.json'));
const data = readJson(p.join(root, project.screens));
const sections = readJson(p.join(root, project.sections));
const CMP = argv.includes('--compare');
const beforeDir = CMP ? p.resolve(val('--compare')) : null;
if (CMP && !fs.existsSync(beforeDir)) throw Error('--compare 뒤에 이전 화면 폴더를 지정하세요: ' + beforeDir);
const NAME = CMP ? '비교 화면 모음' : '화면 모음';
const VERSION = project.version;
const out = p.resolve(val('--out') || (CMP ? p.dirname(beforeDir) : p.join(root, project.galleryRoot, VERSION)));
const galleryRoot = p.join(out, NAME);
const sha = f => crypto.createHash('sha256').update(fs.readFileSync(f)).digest('hex');
const esc = s => String(s).replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;');
const enc = s => s.split('/').map(encodeURIComponent).join('/');
const rel = (from, to) => enc(p.relative(from, to).split(p.sep).join('/'));
const TIERS = data.groups;
const tierShort = t => t;

// 입력 검사
const seen = new Set(), pageIds = new Set(data.menus.flatMap(m => m.groups.flatMap(g => g.pages.map(x => x.id))));
for (const s of data.screens) {
  if (!/^[A-Za-z0-9._-]+$/.test(s.id)) throw Error('화면 ID에는 영문, 숫자, . _ - 만 씁니다: ' + s.id);
  if (s.screen !== undefined && (typeof s.screen !== 'string' || !/^[A-Za-z0-9._-]+$/.test(s.screen))) {
    throw Error(s.id + ': screen(화면 번호)에는 영문, 숫자, . _ - 만 씁니다');
  }
  if (seen.has(s.id)) throw Error('화면 ID 중복: ' + s.id);
  seen.add(s.id);
  if (!pageIds.has(s.page)) throw Error(s.id + ': menus에 없는 page ' + s.page);
  if (!TIERS.includes(s.group)) throw Error(s.id + ': groups에 없는 group ' + s.group);
  if (s.status && !['planned', 'draft', 'reviewed'].includes(s.status)) throw Error(s.id + ': 알 수 없는 설계 상태');
  if (s.doc && !fs.existsSync(p.join(root, s.doc))) throw Error(s.id + ': 설계서 없음 ' + s.doc);
  if (s.status === 'planned') {
    if (s.image || s.svg || s.width != null || s.height != null) throw Error(s.id + ': 예정 화면은 이미지와 크기를 비워 주세요');
  } else {
    if (!s.image || !fs.existsSync(p.join(root, s.image))) throw Error(s.id + ': 이미지 없음 ' + s.image);
    if (!Number.isFinite(s.width) || s.width <= 0 || !Number.isFinite(s.height) || s.height <= 0) throw Error(s.id + ': 이미지 크기를 입력하세요');
    if (s.svg && !fs.existsSync(p.join(root, s.svg))) throw Error(s.id + ': SVG 없음 ' + s.svg);
  }
}

const beforeRecord = s => {
  const file = p.join(beforeDir, s.id + '.json');
  return fs.existsSync(file) ? readJson(file) : null;
};
const beforeFile = s => {
  const previous = beforeRecord(s);
  const image = previous ? previous.image : s.image;
  return image ? p.join(beforeDir, s.id + p.extname(image)) : null;
};
if (CMP) {
  const kinds = new Map();
  if (only.length) for (const id of only) kinds.set(id, null);
  else {
    if (!val('--changes')) throw Error('비교 모드는 --changes <변경 목록.json> 또는 --only <ID>... 가 필요합니다');
    const chg = readJson(p.resolve(val('--changes')));
    for (const id of [...(chg.modify || []), ...(chg.add || [])]) kinds.set(id, null);
  }
  const missing = [...kinds.keys()].filter(id => !seen.has(id));
  if (missing.length) throw Error('screens.json에 없는 화면 ID: ' + missing.join(', '));
  data.screens = data.screens.filter(s => kinds.has(s.id));
  for (const s of data.screens) {
    const bp = beforeFile(s);
    const previous = beforeRecord(s);
    const hasImage = bp && fs.existsSync(bp);
    if (previous) {
      const sameRecord = JSON.stringify(previous) === JSON.stringify(s);
      const sameImage = !s.image || (hasImage && sha(bp) === sha(p.join(root, s.image)));
      s.kind = sameRecord && sameImage ? '동일' : '수정';
    } else {
      s.kind = !hasImage ? '추가' : s.image && sha(bp) === sha(p.join(root, s.image)) ? '동일' : '수정';
    }
  }
}

// 섹션: 화면에 적은 feature/view가 우선하고, 없으면 sections.json의 제목 규칙을 쓴다.
const pick = (rules, title) => { const hit = (rules || []).find(r => new RegExp(r[1]).test(title)); return hit ? hit[0] : null; };
const totals = new Map();
for (const s of readJson(p.join(root, project.screens)).screens) totals.set(s.page, (totals.get(s.page) || 0) + 1);
const levelOf = id => (sections.pages[id] || {}).level ?? (totals.get(id) > sections.min ? 1 : 0);
const unmatched = [];
function arrange(pageId, list) {
  const conf = sections.pages[pageId] || {}, level = levelOf(pageId);
  if (!level) return null;
  const viewOf = s => s.view || pick(sections.viewRules, s.title) || sections.defaultView;
  const featureOf = s => { const f = s.feature || pick(conf.features, s.title); if (!f) unmatched.push(s.id + ' ' + s.title); return f || '기타'; };
  const order = (names, preferred) => [...preferred.filter(n => names.includes(n)), ...names.filter(n => !preferred.includes(n))];
  const split = (items, keyOf, preferred) => {
    const map = new Map();
    for (const s of items) { const k = keyOf(s); (map.get(k) || map.set(k, []).get(k)).push(s); }
    return order([...map.keys()], preferred).map(k => ({ name: k, items: map.get(k) }));
  };
  if (level === 1) return split(list, viewOf, sections.viewOrder).map(x => ({ name: x.name, items: x.items }));
  return split(list, featureOf, (conf.features || []).map(r => r[0])).map(x => ({ name: x.name, subs: split(x.items, viewOf, sections.viewOrder) }));
}

const isWithin = (base, target) => {
  const relative = p.relative(base, target);
  return relative && relative !== '..' && !relative.startsWith('..' + p.sep) && !p.isAbsolute(relative);
};
if (!isWithin(root, galleryRoot)) throw Error('화면 모음 출력 경로는 작업 폴더 안에 있어야 합니다');
const realRoot = fs.realpathSync(root);
let existingAncestor = galleryRoot;
while (!fs.existsSync(existingAncestor)) existingAncestor = p.dirname(existingAncestor);
if (existingAncestor !== root && !isWithin(realRoot, fs.realpathSync(existingAncestor))) {
  throw Error('화면 모음의 실제 출력 경로가 작업 폴더 밖을 가리킵니다');
}
if (fs.existsSync(galleryRoot)) fs.rmSync(galleryRoot, { recursive: true, force: true });
fs.mkdirSync(galleryRoot, { recursive: true });
// 게시본은 화면 파일을 함께 복사해 그 버전 상태를 보존한다. 비교 모드는 원본을 가리킨다.
const place = f => {
  if (!f) return null;
  const from = p.join(root, f);
  if (CMP || !fs.existsSync(from)) return from;
  const to = p.join(out, f);
  fs.mkdirSync(p.dirname(to), { recursive: true });
  fs.copyFileSync(from, to);
  return to;
};

const css = `:root{color-scheme:light dark;--bg:#fafafa;--fg:#171717;--card:#fff;--line:#ddd;--sub:#666;--acc:#2563eb;--side:#f3f4f6}
@media(prefers-color-scheme:dark){:root{--bg:#171717;--fg:#fafafa;--card:#262626;--line:#404040;--sub:#a3a3a3;--acc:#60a5fa;--side:#1f1f1f}}
*{box-sizing:border-box}html{scroll-padding-top:12px}body{margin:0;background:var(--bg);color:var(--fg);font:15px/1.6 Pretendard JP,Pretendard,system-ui,sans-serif}
a{color:inherit}.shell{display:grid;grid-template-columns:300px 1fr;min-height:100vh}
aside{position:sticky;top:0;height:100vh;overflow:auto;background:var(--side);border-right:1px solid var(--line);padding:12px}
aside h1{margin:4px 0 10px;font-size:16px}aside h1 a{text-decoration:none}
input[type=search]{width:100%;padding:9px 12px;border:1px solid var(--line);border-radius:10px;background:var(--card);color:var(--fg);font:inherit}
#results{margin:8px 0 0;padding:0;list-style:none}#results li a{display:block;padding:6px 8px;border-radius:8px;text-decoration:none;font-size:13px;line-height:1.4}
#results li a:hover{background:var(--card)}#results b{display:block;font-size:13px}#results small,.cnt{color:var(--sub);font-size:12px}
#tree details{margin:2px 0}#tree summary{cursor:pointer;padding:4px 6px;font-size:13px;font-weight:600;border-radius:8px}
#tree details details{margin-left:8px}#tree details details summary{font-weight:500}
#tree a{display:block;margin-left:10px;padding:3px 8px;border-radius:8px;font-size:13px;text-decoration:none}#tree a:hover{background:var(--card)}
#tree a[aria-current]{background:var(--fg);color:var(--bg)}#tree a[aria-current] .cnt{color:inherit;opacity:.7}
#tree .sns{margin:2px 0 6px 18px;border-left:1px solid var(--line)}#tree a.sn{margin-left:4px;padding:2px 8px;font-size:12px;color:var(--sub)}#tree a.sn b{margin-right:6px;font:600 12px ui-monospace,Consolas,monospace;color:var(--fg)}#tree a.sn.on{background:var(--card);color:var(--fg);box-shadow:inset 3px 0 var(--acc)}
.grid.grouped,.grouped .grid2{display:block}.sng{margin:0 0 16px;padding:12px 14px 14px;background:var(--side);border:1px solid var(--line);border-radius:14px;scroll-margin-top:var(--fh,150px)}
.sng>header{display:flex;flex-wrap:wrap;align-items:center;gap:4px 10px;margin:0 0 10px}.sid{font:700 17px/1.3 ui-monospace,Consolas,monospace}.sid .pre{color:var(--sub);font-weight:500}.sng>header .copy{margin-left:0}
.stitle{font-weight:600}.smeta{color:var(--sub);font-size:12px}.sgrid.loose{margin:0 0 16px}.sgrid{display:grid;grid-template-columns:repeat(auto-fill,minmax(min(var(--cw,240px),100%),1fr));gap:12px;align-items:start}
@media(max-width:600px){.sng{padding:10px 8px 8px}.sid{font-size:15px}}figcaption .sz{margin-left:6px;font-size:12px;font-weight:400;color:var(--sub)}figcaption .fid{display:block;font:11px/1.5 ui-monospace,Consolas,monospace;color:var(--sub)}
main{padding:16px 20px 40px;min-width:0}.crumb{color:var(--sub);font-size:13px}main h1{margin:2px 0 10px;font-size:22px}
.filters{position:sticky;top:0;z-index:2;padding:8px 0;background:var(--bg);border-bottom:1px solid var(--line);margin-bottom:14px}
.row{display:flex;flex-wrap:wrap;gap:6px;align-items:center;margin:4px 0}.row>span{font-size:12px;color:var(--sub);min-width:44px}
.chip{padding:3px 11px;border:1px solid var(--line);border-radius:14px;background:var(--card);color:var(--fg);font:inherit;font-size:13px;cursor:pointer}
.chip[aria-pressed=true]{background:var(--fg);color:var(--bg);border-color:var(--fg)}#shown{margin-left:auto;font-size:12px;color:var(--sub)}
.zoomrow input{width:min(260px,50vw);accent-color:var(--acc)}.zoomrow output{font-size:12px;color:var(--sub);min-width:48px}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(min(var(--cw,240px),100%),1fr));gap:16px;align-items:start}
figure{margin:0;padding:12px;background:var(--card);border:1px solid var(--line);border-radius:12px;overflow:hidden}figure:target{outline:3px solid var(--acc)}
figcaption{font-size:12px;color:var(--sub);margin-bottom:8px;word-break:break-all}figcaption b{display:block;font-size:15px;color:var(--fg)}
.tag{display:inline-block;margin-left:6px;padding:0 7px;border:1px solid var(--line);border-radius:10px;font-size:11px;color:var(--sub)}
figure img{display:block;width:100%;height:auto;background:#fff;border:1px solid var(--line);border-radius:4px}
.copy{margin-left:8px;padding:0 8px;border:1px solid var(--line);border-radius:10px;background:var(--bg);color:var(--sub);font:inherit;font-size:11px;cursor:pointer}.copy:hover{color:var(--fg)}.copy.ok{background:var(--acc);border-color:var(--acc);color:#fff}
.thumb{cursor:zoom-in}#ov{position:fixed;inset:0;z-index:50;background:rgba(0,0,0,.85);overflow:hidden;touch-action:none}
#ov img{position:absolute;left:0;top:0;max-width:none;background:#fff;transform-origin:0 0;cursor:grab;user-select:none;-webkit-user-drag:none}#ov.drag img{cursor:grabbing}
#ovx{position:fixed;top:12px;right:16px;z-index:51;width:40px;height:40px;border:2px solid #111;box-shadow:0 0 0 2px #fff,0 2px 10px rgba(0,0,0,.5);border-radius:20px;background:rgba(255,255,255,.9);color:#000;font-size:22px;line-height:1;cursor:pointer}
#ovc{position:fixed;left:16px;top:14px;right:70px;z-index:51;color:#fff;font-size:13px;line-height:1.4;text-shadow:0 1px 3px #000;pointer-events:none}@media(hover:none){#ovc .hint{display:none}}
#ovbar{position:fixed;left:50%;bottom:calc(12px + env(safe-area-inset-bottom));transform:translateX(-50%);z-index:51;display:flex;gap:8px;touch-action:manipulation}#ovbar button{min-width:48px;height:48px;padding:0 14px;border:2px solid #111;box-shadow:0 0 0 2px #fff,0 2px 10px rgba(0,0,0,.5);border-radius:24px;background:rgba(255,255,255,.92);color:#000;font:inherit;font-size:14px;white-space:nowrap;cursor:pointer;user-select:none}#ovbar button.arrow{font-size:26px;line-height:1;padding:0}#ovbar button:disabled{opacity:.35;cursor:default}
#subfloat{display:none}@media(min-width:901px){.shell.off #subfloat{display:flex;flex-direction:column;gap:6px;position:fixed;top:52px;left:10px;z-index:5}}#subfloat button{width:60px;min-height:40px;padding:3px 0;white-space:nowrap;touch-action:manipulation}#subfloat button:disabled{opacity:.4;cursor:default}
.subnav{display:flex;gap:6px;margin:0 0 8px}.subnav button{flex:1;min-height:40px;white-space:nowrap;touch-action:manipulation}.subnav button:disabled{opacity:.4;cursor:default}
.links{margin-top:8px;font-size:12px}.links a{margin-right:10px}.empty{padding:40px 0;color:var(--sub)}
ul.list{list-style:none;margin:4px 0 20px;padding:0;display:grid;grid-template-columns:repeat(auto-fill,minmax(min(260px,100%),1fr));gap:8px}ul.list li{margin:0}ul.list a{height:100%}ul.list a{display:block;padding:10px 14px;background:var(--card);border:1px solid var(--line);border-radius:12px;text-decoration:none}
h2{font-size:17px;margin:24px 0 10px}#menubtn{display:none}[hidden]{display:none!important}
.sidehead{display:flex;align-items:center;justify-content:space-between;gap:8px}.sidehead h1{margin:4px 0 10px}#sideclose{margin-bottom:6px;white-space:nowrap}
#sideopen{display:none}.shell.off{grid-template-columns:1fr}.shell.off aside{display:none}.shell.off main{padding-left:76px}.shell.off #sideopen{display:inline-block;position:fixed;top:10px;left:10px;z-index:5}
@media(max-width:900px){.shell{display:block}aside{position:static;height:auto;max-height:none;border-right:0;border-bottom:1px solid var(--line)}#menubtn{display:inline-block;margin:6px 0}aside.closed #tree,aside.closed #results{display:none}#sideclose,#sideopen,.shell.off #sideopen{display:none}.shell.off aside{display:block}.shell.off main{padding-left:20px}}
figure.sel{outline:3px solid var(--acc);outline-offset:4px;border-radius:6px}
a:focus-visible,button:focus-visible,summary:focus-visible,input:focus-visible{outline:2px solid var(--acc);outline-offset:2px}
#help{position:fixed;inset:0;z-index:60;background:rgba(0,0,0,.6);display:flex;align-items:center;justify-content:center;padding:16px}.hbox{max-height:90vh;overflow:auto;background:var(--card);color:var(--fg);border:1px solid var(--line);border-radius:14px;padding:18px 24px;max-width:560px;width:100%}.hbox h2{margin:0 0 6px}.hbox h3{margin:14px 0 4px;font-size:13px;color:var(--sub)}.hbox ul{margin:0;padding-left:18px;font-size:14px;line-height:1.9}kbd{display:inline-block;min-width:20px;padding:0 6px;border:1px solid var(--line);border-bottom-width:2px;border-radius:5px;background:var(--bg);font-size:12px;line-height:1.6;text-align:center}.hbox .chip{margin-top:14px}
#helpbtn{position:fixed;right:18px;bottom:18px;z-index:5;width:36px;height:36px;border:1px solid var(--line);border-radius:18px;background:var(--card);color:var(--sub);font:inherit;font-size:16px;cursor:pointer}#helpbtn:hover{color:var(--fg)}
.grid.cmpg,.cmpg .sgrid{grid-template-columns:repeat(auto-fill,minmax(min(calc(var(--cw,240px)*2 + 50px),100%),1fr))}.cmp{display:grid;grid-template-columns:1fr 1fr;gap:8px}.cmp .side{min-width:0}.cmp .lab{display:block;margin-bottom:2px;font-size:11px;color:var(--sub)}.cmp .side.now .lab{color:var(--acc);font-weight:700}.cmp .side.now img{border-color:var(--acc)}
.tag.k-추가{color:#15803d;border-color:#15803d}.tag.k-수정{color:var(--acc);border-color:var(--acc)}.tag.k-동일{opacity:.7}.banner{margin:6px 0 12px;padding:8px 12px;border:1px dashed var(--acc);border-radius:10px;font-size:13px;color:var(--sub)}
@media(hover:none){#helpbtn{display:none}#totop{bottom:18px!important}}
#totop{position:fixed;right:18px;bottom:64px;z-index:5;width:44px;height:44px;border:1px solid var(--line);border-radius:22px;background:var(--card);color:var(--fg);font-size:20px;line-height:1;cursor:pointer;box-shadow:0 2px 8px rgba(0,0,0,.25)}#toast{position:fixed;left:50%;bottom:24px;transform:translateX(-50%);z-index:6;padding:8px 14px;border-radius:18px;background:rgba(0,0,0,.82);color:#fff;font-size:13px;pointer-events:none;white-space:nowrap}#totop:hover{background:var(--acc);border-color:var(--acc);color:#fff}
.grid.sectioned{display:block}.grid2{display:grid;grid-template-columns:repeat(auto-fill,minmax(min(var(--cw,240px),100%),1fr));gap:16px;align-items:start}.cmpg .grid2{grid-template-columns:repeat(auto-fill,minmax(min(calc(var(--cw,240px)*2 + 50px),100%),1fr))}
.toc{display:flex;flex-wrap:wrap;gap:6px;margin:0 0 8px}.toc .tocbtn{margin-left:auto}details.sec{margin:0 0 20px;scroll-margin-top:var(--fh,150px)}details.sec>summary{cursor:pointer;border-bottom:2px solid var(--line);margin-bottom:8px}details.sec>summary h2{display:inline;margin:0;font-size:18px}details.sub{margin:0 0 12px}details.sub>summary{cursor:pointer;margin:6px 0}details.sub>summary h3{display:inline;margin:0;font-size:14px;color:var(--sub)}`;

// 사이드바 + 검색 공통 스크립트 (search-index.js의 GALLERY 데이터 사용)
const js = `(function(){var G=window.GALLERY;if(!G)return;var root=document.body.dataset.root,cur=document.body.dataset.sub||'';
var q=document.getElementById('q'),res=document.getElementById('results'),tree=document.getElementById('tree'),side=document.querySelector('aside');
function u(h){return root+'/'+h}function esc(s){return String(s).replace(/[&<>"]/g,function(c){return{'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]})}
var subs={};var h='';G.menus.forEach(function(l){h+='<details'+(l.subs.some(function(s){return s.id===cur})?' open':'')+'><summary>'+esc(l.label)+'</summary>';
l.parents.forEach(function(t){var open=t.subs.some(function(s){return s.id===cur});h+='<details'+(open?' open':'')+'><summary>'+esc(t.id+' '+t.name)+'</summary>';
t.subs.forEach(function(s){subs[s.id]=s;h+='<a href'+'="'+u(s.href)+'"'+(s.id===cur?' aria-current="page"':'')+'>'+esc(s.id+' '+s.name)+' <span class="cnt">'+s.n+'</span></a>';
if(s.id===cur){var seen=new Set(),sn='';G.screens.forEach(function(x){if(x[4]===cur&&x[5]&&!seen.has(x[5])){seen.add(x[5]);var k=x[5].indexOf(cur+'-')===0?x[5].slice(cur.length+1):x[5];sn+='<a class="sn" href="#sn-'+x[5]+'" title="'+esc(x[5])+'"><b>'+esc(k)+'</b>'+esc(x[1].replace(/ · \\d+px$/,''))+'</a>'}});if(sn)h+='<div class="sns">'+sn+'</div>'}});h+='</details>'});h+='</details>'});
tree.innerHTML=h;var c=tree.querySelector('[aria-current]');if(c)c.scrollIntoView({block:'center'});
var sng=[].slice.call(document.querySelectorAll('.sng')),snl=Object.create(null),onA=null,rq=0;tree.querySelectorAll('a.sn').forEach(function(a){snl[a.getAttribute('href').slice(4)]=a});
function spy(){rq=0;var fl=document.querySelector('.filters'),lim=(fl?fl.getBoundingClientRect().bottom:0)+80,end=innerHeight+scrollY>=document.documentElement.scrollHeight-4,hit=null;for(var i=0;i<sng.length;i++){var s=sng[i];if(s.hidden||!s.offsetParent)continue;var tp=s.getBoundingClientRect().top;if(!hit||tp<=lim||(end&&tp<innerHeight))hit=s;else break}
if(end){var hs=decodeURIComponent(location.hash.slice(1)),he=hs.indexOf('sn-')===0&&document.getElementById(hs);if(he&&!he.hidden&&he.offsetParent&&he.getBoundingClientRect().top<innerHeight)hit=he}
var a=hit?snl[hit.dataset.sn]:null;if(a===onA)return;if(onA)onA.classList.remove('on');onA=a;if(!a)return;a.classList.add('on');var ar=a.getBoundingClientRect(),sr=side.getBoundingClientRect();if(ar.top<sr.top+40||ar.bottom>sr.bottom-10)side.scrollTop+=ar.top-sr.top-sr.height/2}
if(sng.length){addEventListener('scroll',function(){if(!rq)rq=requestAnimationFrame(spy)},{passive:true});document.addEventListener('click',function(){setTimeout(spy,0)});spy()}
document.getElementById('menubtn').onclick=function(){side.classList.toggle('closed')};
var shell=document.querySelector('.shell');function setSide(off){shell.classList.toggle('off',off);try{localStorage.setItem('gallery-side',off?'off':'on')}catch(x){}}
document.getElementById('sideclose').onclick=function(){setSide(true)};document.getElementById('sideopen').onclick=function(){setSide(false);q.focus()};
var sd=null;try{sd=localStorage.getItem('gallery-side')}catch(x){}if(sd==='off')shell.classList.add('off');
document.addEventListener('keydown',function(e){if(e.code!=='BracketLeft'||e.ctrlKey||e.metaKey||e.altKey||document.getElementById('ov'))return;var t=e.target,n=t&&t.tagName;if(n==='INPUT'||n==='TEXTAREA'||n==='SELECT'||(t&&t.isContentEditable))return;e.preventDefault();if(window.innerWidth>900)setSide(!shell.classList.contains('off'));else side.classList.toggle('closed')});
var tb=document.getElementById('totop');function chkTop(){tb.hidden=window.scrollY<400}tb.onclick=function(){window.scrollTo({top:0,behavior:'smooth'})};addEventListener('scroll',chkTop,{passive:true});chkTop();
var flat=[];G.menus.forEach(function(l){l.parents.forEach(function(t){t.subs.forEach(function(s){flat.push(s)})})});
function subAt(d){var i=-1;flat.forEach(function(s,k){if(s.id===cur)i=k});return (i<0?(d>0?flat[0]:null):flat[i+d])||null}
function goSub(d){var n=subAt(d);if(n)location.href=u(n.href)}
[['subprev',-1,'이전 메뉴'],['subnext',1,'다음 메뉴'],['subprev2',-1,'이전 메뉴'],['subnext2',1,'다음 메뉴']].forEach(function(x){var b=document.getElementById(x[0]),n=subAt(x[1]);b.disabled=!n;if(n){b.title=n.id+' '+n.name;b.setAttribute('aria-label',x[2]+': '+n.id+' '+n.name)}b.onclick=function(){goSub(x[1])}});
function focusQ(){if(window.innerWidth>900)setSide(false);else side.classList.remove('closed');q.focus();q.select()}
var help=null,lastF=null;function hideHelp(){if(help){help.remove();help=null;if(lastF&&lastF.focus)lastF.focus()}}
var HT=[['사이드바','<kbd>[</kbd> 접기/펴기','<kbd>/</kbd> 검색창으로 이동 (<kbd>Esc</kbd> 지우고 나가기)','<kbd>,</kbd> <kbd>.</kbd> 이전/다음 하위 메뉴 페이지 (사이드바의 이전/다음 메뉴 버튼, 접으면 왼쪽의 이전/다음 버튼)','목록·검색 결과에서 <kbd>↑</kbd> <kbd>↓</kbd> 이동, <kbd>Enter</kbd> 열기'],
['필터와 이미지 폭','<kbd>T</kbd> 구분 필터 다음 (<kbd>Shift</kbd>+<kbd>T</kbd> 이전)','<kbd>W</kbd> 화면 폭 필터 다음 (<kbd>Shift</kbd>+<kbd>W</kbd> 이전)','<kbd>A</kbd> 변경(수정/추가/동일) 필터 다음 — 비교 화면 모음만','<kbd>-</kbd> <kbd>=</kbd> 이미지 가로 폭 줄이기/늘리기, <kbd>0</kbd> 초기화'],
['화면 선택','<kbd>J</kbd> <kbd>K</kbd> 다음/이전 화면 선택, <kbd>Enter</kbd> 이미지 열기, <kbd>Esc</kbd> 선택 해제','<kbd>C</kbd> 화면 ID 복사, <kbd>S</kbd> SVG, <kbd>P</kbd> PNG, <kbd>D</kbd> 설계서 열기'],
['이미지 보기','아래 버튼: 이전/다음 화면, 화면에 맞춤, 이전/이후 전환(비교 화면 모음만)','<kbd>←</kbd> <kbd>→</kbd> (또는 <kbd>↑</kbd> <kbd>↓</kbd>) 이전/다음 화면, <kbd>Home</kbd> <kbd>End</kbd> 처음/끝','<kbd>-</kbd> <kbd>=</kbd> 축소/확대, <kbd>0</kbd> 화면에 맞춤, <kbd>Shift</kbd>+방향키 이동','<kbd>V</kbd> 이전/이후 전환(확대·위치 유지) — 비교 화면 모음만','마우스 휠·터치 핀치 확대/축소, 드래그 이동, <kbd>C</kbd> <kbd>S</kbd> <kbd>P</kbd> <kbd>D</kbd> 그대로 사용, <kbd>Esc</kbd> 닫기'],
['섹션','<kbd>N</kbd> 다음 섹션 (<kbd>Shift</kbd>+<kbd>N</kbd> 이전)','<kbd>G</kbd> 섹션 전체 접기/펴기','섹션 제목에서 <kbd>Enter</kbd> 접기/펴기'],['기타','<kbd>?</kbd> 이 도움말, <kbd>Tab</kbd> 모든 버튼·링크 이동']];
function showHelp(){if(help)return;lastF=document.activeElement;help=document.createElement('div');help.id='help';help.setAttribute('role','dialog');help.setAttribute('aria-modal','true');help.setAttribute('aria-label','키보드 단축키');
help.innerHTML='<div class="hbox"><h2>키보드 단축키</h2>'+HT.map(function(g){return '<h3>'+g[0]+'</h3><ul>'+g.slice(1).map(function(x){return '<li>'+x+'</li>'}).join('')+'</ul>'}).join('')+'<button class="chip" type="button">닫기 (Esc)</button></div>';
document.body.appendChild(help);help.querySelector('button').focus();help.addEventListener('click',function(e){if(e.target===help||e.target.closest('button'))hideHelp()})}
document.getElementById('helpbtn').onclick=showHelp;
window.addEventListener('keydown',function(e){if(!help)return;if(e.key==='Escape'||e.key==='?'){e.preventDefault();hideHelp()}else if(e.key==='Tab')e.preventDefault();e.stopPropagation()},true);
document.addEventListener('keydown',function(e){if(e.ctrlKey||e.metaKey||e.altKey)return;var t=e.target,n=t&&t.tagName;if(n==='INPUT'||n==='TEXTAREA'||n==='SELECT'||(t&&t.isContentEditable))return;
if(e.key==='?'){e.preventDefault();showHelp();return}if(document.getElementById('ov'))return;
if(e.code==='Slash'&&!e.shiftKey){e.preventDefault();focusQ()}else if(e.code==='Comma'){e.preventDefault();goSub(-1)}else if(e.code==='Period'){e.preventDefault();goSub(1)}});
q.addEventListener('keydown',function(e){if(e.key==='Escape'){if(q.value){q.value='';run()}q.blur()}else if(e.key==='ArrowDown'){var a=(res.hidden?tree:res).querySelector('a,summary');if(a){e.preventDefault();a.focus()}}});
side.addEventListener('keydown',function(e){var t=e.target;if(!t||(t.tagName!=='A'&&t.tagName!=='SUMMARY')||(e.key!=='ArrowDown'&&e.key!=='ArrowUp'))return;
var L=[].slice.call((res.hidden?tree:res).querySelectorAll('a,summary')).filter(function(x){return x.offsetParent}),i=L.indexOf(t);if(i<0)return;e.preventDefault();var d=e.key==='ArrowDown'?1:-1;if(i+d<0)q.focus();else if(L[i+d])L[i+d].focus()});
function run(){var v=q.value.trim().toLowerCase();if(!v){res.hidden=true;tree.hidden=false;return}
var out=[],n=0;for(var i=0;i<G.screens.length;i++){var s=G.screens[i],sb=subs[s[4]];
if((s[0]+' '+s[1]+' '+s[5]+' '+sb.name+' '+s[4]).toLowerCase().indexOf(v)>=0){n++;if(out.length<150)out.push('<li><a href'+'="'+u(sb.href)+'#'+s[0]+'"><b>'+esc(s[0])+'</b>'+esc(s[1])+' <small>'+esc(s[2]+(s[3]?' · '+s[3]+'px':' · 설계 예정'))+'</small></a></li>')}}
res.innerHTML='<li class="cnt" style="padding:4px 8px">'+n+'개 일치'+(n>150?' (앞 150개 표시)':'')+'</li>'+out.join('');res.hidden=false;tree.hidden=true}
q.addEventListener('input',run)})();`;

const shell = (title, sub, dir, main) => '<!doctype html><html lang="ko"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>' + esc(title) + '</title><style>' + css + '</style></head><body data-root="' + (rel(dir, galleryRoot) || '.') + '"' + (sub ? ' data-sub="' + sub.id + '"' : '') + '><div class="shell"><aside class="closed"><div class="sidehead"><h1><a href="' + rel(dir, p.join(galleryRoot, 'index.html')) + '">' + esc(NAME + ' ' + VERSION) + '</a></h1><button class="chip" id="sideclose" type="button" aria-label="사이드바 닫기" title="사이드바 닫기">&laquo; 닫기</button></div><button class="chip" id="menubtn" type="button">메뉴 열기/닫기</button><div class="subnav"><button class="chip" id="subprev" type="button">&lsaquo; 이전 메뉴</button><button class="chip" id="subnext" type="button">다음 메뉴 &rsaquo;</button></div><input id="q" type="search" placeholder="전체 화면 ID 또는 이름 검색" aria-label="전체 화면 검색"><ul id="results" hidden></ul><div id="tree"></div></aside><main><button class="chip" id="sideopen" type="button" aria-label="사이드바 열기" title="사이드바 열기">&raquo; 메뉴</button><div id="subfloat"><button class="chip" id="subprev2" type="button">&lsaquo; 이전</button><button class="chip" id="subnext2" type="button">다음 &rsaquo;</button></div>' + main + '</main></div><button id="totop" type="button" aria-label="맨 위로" title="맨 위로" hidden>&uarr;</button><button id="helpbtn" type="button" aria-label="키보드 단축키 보기" title="키보드 단축키 (?)">?</button><script src="' + rel(dir, p.join(galleryRoot, 'search-index.js')) + '"></script><script>' + js + '</script></body></html>';

const pageScript = '<script>(function(){var CMP=' + (CMP ? 1 : 0) + ',vi=1,hold=false,tg="",fs=[].slice.call(document.querySelectorAll("figure")),st={t:"",w:"",k:""},sh=document.getElementById("shown");' +
  'function apply(){var n=0;fs.forEach(function(f){var ok=(!st.t||f.dataset.t===st.t)&&(!st.w||f.dataset.w===st.w)&&(!st.k||f.dataset.k===st.k);f.hidden=!ok;if(ok)n++});sh.textContent=n+" / "+fs.length+"개 표시";document.getElementById("empty").hidden=n>0;document.querySelectorAll(".sng").forEach(function(h){h.hidden=!h.querySelector("figure:not([hidden])")});secs()}' +
  'document.querySelectorAll(".chip[data-g]").forEach(function(b){b.addEventListener("click",function(){var g=b.dataset.g;st[g]=b.dataset.v;document.querySelectorAll(".chip[data-g="+g+"]").forEach(function(o){o.setAttribute("aria-pressed",o===b)});apply()})});' +
  'document.addEventListener("click",function(e){var b=e.target.closest(".copy");if(!b)return;var t=b.dataset.copy;function done(){b.textContent="복사됨";b.classList.add("ok");setTimeout(function(){b.textContent="복사";b.classList.remove("ok")},1200)}' +
  'function fb(){var a=document.createElement("textarea");a.value=t;a.style.position="fixed";a.style.opacity="0";document.body.appendChild(a);a.select();try{document.execCommand("copy")}catch(x){}a.remove();done()}' +
  'if(navigator.clipboard&&window.isSecureContext)navigator.clipboard.writeText(t).then(done,fb);else fb()});' +
  'var cw=document.getElementById("cw"),cv=document.getElementById("cwv"),gr=document.querySelector(".grid");function setW(v){v=Math.min(900,Math.max(140,+v||240));cw.value=v;cv.textContent=v+"px";gr.style.setProperty("--cw",v+"px");try{localStorage.setItem("gallery-cw",v)}catch(x){}}' +
  'cw.addEventListener("input",function(){setW(cw.value)});document.getElementById("cwr").onclick=function(){setW(240)};var sv=null;try{sv=localStorage.getItem("gallery-cw")}catch(x){}if(sv)setW(sv);' +
  'var ov=null,im,sc,tx,ty,fit,id;function put(){im.style.transform="translate("+tx+"px,"+ty+"px) scale("+sc+")";var c=document.getElementById("ovc");c.textContent=id+(tg?" · "+tg:"")+" · "+Math.round(sc/fit*100)+"%";var h=document.createElement("span");h.className="hint";h.textContent=" · 휠·핀치 확대/축소 · 드래그 이동 · ←→ 이전/다음 · -/+ 확대 · 0 맞춤"+(CMP?" · V 이전/이후":"")+" · ? 단축키 · Esc 닫기";c.appendChild(h)}' +
  'function fitView(){var W=innerWidth,H=innerHeight,top=56,area=Math.max(100,H-top-72);fit=Math.min(W*0.96/im.naturalWidth,area/im.naturalHeight,1);sc=fit;tx=(W-im.naturalWidth*sc)/2;ty=top+(area-im.naturalHeight*sc)/2;put()}' +
  'function bar(){var b=document.createElement("div");b.id="ovbar";b.setAttribute("role","toolbar");b.setAttribute("aria-label","이미지 보기 조작");var v=vis().filter(function(f){return f.querySelector(".thumb")}),f=document.getElementById(id),i=v.indexOf(f);' +
  'function add(k,label,aria,off,run){var x=document.createElement("button");x.type="button";x.dataset.o=k;x.textContent=label;x.setAttribute("aria-label",aria);x.title=aria;x.disabled=off;if(k==="prev"||k==="next")x.className="arrow";x.onclick=function(){run();var n=document.querySelector("#ovbar [data-o="+k+"]");if(n&&!n.disabled)n.focus()};b.appendChild(x)}' +
  'add("prev","‹","이전 화면 (←)",i<=0,function(){step(-1)});add("fit","맞춤","화면에 맞춤 (0)",false,fitView);if(CMP)add("swap","이전/이후","이전/이후 전환 (V)",!f||f.querySelectorAll(".thumb").length<2,swap);add("next","›","다음 화면 (→)",i<0||i>=v.length-1,function(){step(1)});document.body.appendChild(b)}' +
  'function zoom(f,cx,cy){var n=Math.min(Math.max(sc*f,fit*0.2),fit*10);f=n/sc;tx=cx-(cx-tx)*f;ty=cy-(cy-ty)*f;sc=n;put()}' +
  'function closeOv(){if(ov){im.onload=null;ov.remove();document.getElementById("ovx").remove();document.getElementById("ovc").remove();var ob=document.getElementById("ovbar");if(ob)ob.remove();ov=null}}' +
  'function openOv(src,name,tag){closeOv();id=name;tg=tag||"";hold=false;ov=document.createElement("div");ov.id="ov";im=new Image();im.alt=name;ov.appendChild(im);document.body.appendChild(ov);' +
  'var x=document.createElement("button");x.id="ovx";x.type="button";x.textContent="\\u00d7";x.setAttribute("aria-label","닫기");x.onclick=closeOv;document.body.appendChild(x);var c=document.createElement("div");c.id="ovc";document.body.appendChild(c);bar();' +
  'im.onload=function(){if(hold){hold=false;put();return}fitView()};im.src=src;' +
  'ov.addEventListener("wheel",function(e){e.preventDefault();zoom(e.deltaY<0?1.15:1/1.15,e.clientX,e.clientY)},{passive:false});' +
  'var P={},pin=null,d=null,mv=false,sx=0,sy=0;function ids(){return Object.keys(P)}' +
  'ov.addEventListener("pointerdown",function(e){P[e.pointerId]={x:e.clientX,y:e.clientY};try{ov.setPointerCapture(e.pointerId)}catch(x){}ov.classList.add("drag");var k=ids();' +
  'if(k.length===1){d={x:e.clientX-tx,y:e.clientY-ty};mv=false;sx=e.clientX;sy=e.clientY}else if(k.length===2){mv=true;d=null;var a=P[k[0]],b=P[k[1]];pin={dist:Math.hypot(a.x-b.x,a.y-b.y)||1,sc:sc,tx:tx,ty:ty,cx:(a.x+b.x)/2,cy:(a.y+b.y)/2}}});' +
  'ov.addEventListener("pointermove",function(e){if(!P[e.pointerId])return;P[e.pointerId]={x:e.clientX,y:e.clientY};var k=ids();' +
  'if(k.length>=2&&pin){var a=P[k[0]],b=P[k[1]],n=Math.min(Math.max(pin.sc*(Math.hypot(a.x-b.x,a.y-b.y)||1)/pin.dist,fit*0.2),fit*10),f=n/pin.sc,cx=(a.x+b.x)/2,cy=(a.y+b.y)/2;tx=cx-(pin.cx-pin.tx)*f;ty=cy-(pin.cy-pin.ty)*f;sc=n;put()}' +
  'else if(d){if(!mv&&Math.hypot(e.clientX-sx,e.clientY-sy)<5)return;mv=true;tx=e.clientX-d.x;ty=e.clientY-d.y;put()}});' +
  'function up(e){if(!P[e.pointerId])return;delete P[e.pointerId];var k=ids();pin=null;if(k.length===1){var r=P[k[0]];d={x:r.x-tx,y:r.y-ty};mv=true}else if(!k.length){d=null;ov.classList.remove("drag");if(e.type==="pointerup"&&!mv&&e.target===ov)closeOv()}}' +
  'ov.addEventListener("pointerup",up);ov.addEventListener("pointercancel",up)}' +
  'var toast=null,tt;function say(m){if(!toast){toast=document.createElement("div");toast.id="toast";document.body.appendChild(toast)}toast.textContent=m;toast.hidden=false;clearTimeout(tt);tt=setTimeout(function(){toast.hidden=true},1600)}' +
  'function cyc(g,d){var cs=[].slice.call(document.querySelectorAll(".chip[data-g="+g+"]"));if(cs.length<2)return;var i=0;cs.forEach(function(c,k){if(c.getAttribute("aria-pressed")==="true")i=k});var n=cs[(i+d+cs.length)%cs.length];n.click();say((g==="t"?"구분":g==="k"?"변경":"화면 폭")+": "+n.textContent+" \\u00b7 "+sh.textContent)}' +
  'document.addEventListener("keydown",function(e){if(ov||e.ctrlKey||e.metaKey||e.altKey)return;var t=e.target,tn=t&&t.tagName;if((tn==="INPUT"&&t.type!=="range")||tn==="TEXTAREA"||tn==="SELECT"||(t&&t.isContentEditable))return;var g=e.code==="KeyT"?"t":e.code==="KeyW"?"w":e.code==="KeyA"?"k":"";if(!g)return;e.preventDefault();cyc(g,e.shiftKey?-1:1)});' +
  'function step(dir){var vis=fs.filter(function(f){return !f.hidden&&f.querySelector(".thumb")}),i=-1;vis.forEach(function(f,k){if(f.id===id)i=k});var n=vis[i+dir];if(i<0||!n)return;show(n);pick(n);history.replaceState(null,"","#"+n.id)}' +
  'function th(f){var ts=f.querySelectorAll(".thumb");return ts[Math.min(vi,ts.length-1)]}function show(f){var a=th(f);if(!a){say("설계 예정 화면입니다");return}openOv(a.href,f.id,a.dataset.v||"")}' +
  'function swap(){var f=document.getElementById(id),ts=f.querySelectorAll(".thumb");if(ts.length<2)return;vi=vi?0:1;var a=ts[vi];tg=a.dataset.v||"";hold=true;im.src=a.href;put()}' +
  'var sel=null;function vis(){return fs.filter(function(f){return !f.hidden})}function pick(f){if(f)for(var q=f.closest("details");q;q=q.parentElement.closest("details"))q.open=true;if(sel)sel.classList.remove("sel");sel=f||null;if(sel){sel.classList.add("sel");sel.scrollIntoView({block:"center"})}}' +
  'function move(dd){var v=vis().filter(function(f){return !f.closest("details:not([open])")});if(!v.length)return;var i=sel?v.indexOf(sel):-1,n;if(i<0){var k=0;while(k<v.length-1&&v[k].getBoundingClientRect().bottom<60)k++;n=v[k]}else n=v[Math.max(0,Math.min(v.length-1,i+dd))];pick(n)}' +
  'function curFig(){return ov?document.getElementById(id):(sel&&!sel.hidden?sel:null)}' +
  'function act(w){var f=curFig();if(!f){say("J/K로 화면을 먼저 선택하세요");return}if(w==="c"){f.querySelector(".copy").click();say(f.id+" 복사")}else{var kk=w;if((w==="s"||w==="p")&&ov&&vi===0&&f.querySelector(".links a[data-k=b"+w+"]"))kk="b"+w;var l=f.querySelector(".links a[data-k="+kk+"]");if(l)l.click()}}' +
  'document.addEventListener("keydown",function(e){if(e.ctrlKey||e.metaKey||e.altKey)return;var t=e.target,tn=t&&t.tagName;if((tn==="INPUT"&&t.type!=="range")||tn==="TEXTAREA"||tn==="SELECT"||(t&&t.isContentEditable))return;var c=e.code,k=e.key;' +
  'if(c==="KeyV"&&ov){e.preventDefault();swap();return}' +
  'if(c==="KeyC"||c==="KeyS"||c==="KeyP"||c==="KeyD"){e.preventDefault();act(c.slice(3).toLowerCase());return}' +
  'if(c==="Digit0"||c==="Numpad0"){e.preventDefault();if(ov)fitView();else setW(240);return}' +
  'if(ov){var v=vis().filter(function(f){return f.querySelector(".thumb")}),n=null;if(k==="Home")n=v[0];else if(k==="End")n=v[v.length-1];if(n){e.preventDefault();show(n);pick(n);history.replaceState(null,"","#"+n.id)}return}' +
  'if(c==="KeyJ"){e.preventDefault();move(1)}else if(c==="KeyK"){e.preventDefault();move(-1)}' +
  'else if(k==="Enter"&&sel&&!sel.hidden&&tn!=="BUTTON"&&tn!=="A"&&tn!=="SUMMARY"){e.preventDefault();show(sel)}' +
  'else if(k==="Escape"&&sel)pick(null)});' +
  'document.addEventListener("keydown",function(e){var k=e.key,t=e.target,tn=t&&t.tagName;if(!e.ctrlKey&&!e.metaKey&&!e.altKey&&(k==="-"||k==="="||k==="+")&&!(tn==="TEXTAREA"||tn==="SELECT"||(tn==="INPUT"&&t.type!=="range")||(t&&t.isContentEditable))){e.preventDefault();var up=k!=="-";if(ov)zoom(up?1.15:1/1.15,innerWidth/2,innerHeight/2);else setW(+cw.value+(up?20:-20));return}' +
  'if(e.key==="Escape")closeOv();else if(ov&&!e.ctrlKey&&!e.metaKey&&!e.altKey){var k=e.key;if(e.shiftKey&&k.indexOf("Arrow")===0){e.preventDefault();if(k==="ArrowLeft")tx+=80;else if(k==="ArrowRight")tx-=80;else if(k==="ArrowUp")ty+=80;else ty-=80;put()}else if(k==="ArrowLeft"||k==="ArrowUp"){e.preventDefault();step(-1)}else if(k==="ArrowRight"||k==="ArrowDown"){e.preventDefault();step(1)}}});' +
  'document.addEventListener("click",function(e){var a=e.target.closest(".thumb");if(!a||e.metaKey||e.ctrlKey||e.shiftKey)return;e.preventDefault();var f=a.closest("figure");if(a.dataset.i)vi=+a.dataset.i;pick(f);openOv(a.href,f.id,a.dataset.v||"")});' +
  'function jump(){var id=decodeURIComponent(location.hash.slice(1)),f=id&&document.getElementById(id);if(f&&f.hidden){document.querySelector(".chip[data-g=t][data-v=\\"\\"]").click();document.querySelector(".chip[data-g=w][data-v=\\"\\"]").click();var kc=document.querySelector(".chip[data-g=k][data-v=\\"\\"]");if(kc)kc.click()}if(f)setTimeout(function(){if(f.tagName==="FIGURE")pick(f);else{for(var q=f.closest("details");q;q=q.parentElement.closest("details"))q.open=true;f.scrollIntoView({block:"start"})}},150)}' +
  'function secs(){document.querySelectorAll("details.sec,details.sub").forEach(function(s){var all=s.querySelectorAll("figure"),v=0;all.forEach(function(f){if(!f.hidden)v++});s.hidden=!v;var t=v===all.length?String(v):v+" / "+all.length;s.querySelector("summary .cnt").textContent=t;var b=s.id&&document.querySelector(".toc [data-sec="+s.id+"]");if(b){b.hidden=!v;b.querySelector(".cnt").textContent=t}})}' +
  'var allb=document.getElementById("allsec"),tocEl=document.querySelector(".toc");function secList(){return [].slice.call(document.querySelectorAll("details.sec")).filter(function(s){return !s.hidden})}' +
  'function fh(){var h=document.querySelector(".filters"),m=h&&getComputedStyle(h).position==="sticky"?h.offsetHeight+8:8;document.documentElement.style.setProperty("--fh",m+"px")}fh();addEventListener("resize",fh);' +
  'function goSec(s){if(!s)return;s.open=true;fh();s.scrollIntoView({block:"start"});say(s.querySelector("h2").textContent)}' +
  'function stepSec(d){var L=secList(),top=parseFloat(getComputedStyle(document.documentElement).getPropertyValue("--fh"))||8,i=-1;L.forEach(function(s,k){if(s.getBoundingClientRect().top<=top+20)i=k});var cur=i>=0?L[i].getBoundingClientRect().top:0,n=d>0?i+1:(i>=0&&cur<top-4?i:i-1);goSec(L[Math.max(0,Math.min(L.length-1,n))])}' +
  'function toggleAll(){var L=[].slice.call(document.querySelectorAll("details.sec"));if(!L.length)return;var close=L.some(function(s){return s.open});L.forEach(function(s){s.open=!close});allb.textContent=close?"전체 펴기":"전체 접기"}' +
  'if(allb)allb.onclick=toggleAll;if(tocEl)tocEl.addEventListener("click",function(e){var b=e.target.closest("[data-sec]");if(b)goSec(document.getElementById(b.dataset.sec))});' +
  'document.addEventListener("keydown",function(e){if(ov||e.ctrlKey||e.metaKey||e.altKey)return;var t=e.target,tn=t&&t.tagName;if((tn==="INPUT"&&t.type!=="range")||tn==="TEXTAREA"||tn==="SELECT"||(t&&t.isContentEditable))return;if(e.code==="KeyN"){e.preventDefault();stepSec(e.shiftKey?-1:1)}else if(e.code==="KeyG"){e.preventDefault();toggleAll()}});' +
  'apply();jump();addEventListener("hashchange",jump)})()</script>';


// 페이지 생성
const pages = data.menus.flatMap(m => m.groups.flatMap(g => g.pages.map(x => ({ ...x, label: m.label, parent: g }))));
const bySub = new Map(); let made = 0;
for (const s of data.screens) (bySub.get(s.page) || bySub.set(s.page, []).get(s.page)).push(s);
const pageFile = sub => p.join(galleryRoot, sub.id + ' ' + NAME + '.html');

for (const sub of pages) {
  const list = bySub.get(sub.id) || [];
  if (!list.length) continue;
  const dir = galleryRoot;
  const tiers = TIERS.filter(t => list.some(s => s.group === t));
  const widths = [...new Set(list.map(s => s.width).filter(Number.isFinite))].sort((a, b) => a - b);
  const chip = (g, v, label, on) => '<button class="chip" type="button" data-g="' + g + '" data-v="' + esc(v) + '" aria-pressed="' + on + '">' + esc(label) + '</button>';
  const cnt = fn => list.filter(fn).length;
  const filters = '<div class="filters"><div class="row"><span>구분</span>' + chip('t', '', '전체 ' + list.length, true) + tiers.map(t => chip('t', t, t + ' ' + cnt(s => s.group === t), false)).join('') + '<span id="shown"></span></div>' +
    (CMP ? '<div class="row"><span>변경</span>' + chip('k', '', '전체', true) + ['수정', '추가', '동일'].filter(k => cnt(s => s.kind === k)).map(k => chip('k', k, k + ' ' + cnt(s => s.kind === k), false)).join('') + '</div>' : '') +
    '<div class="row"><span>화면 폭</span>' + chip('w', '', '전체', true) + widths.map(w => chip('w', String(w), w + 'px ' + cnt(s => s.width === w), false)).join('') + '</div>' +
    '<div class="row zoomrow"><span>이미지 폭</span><input id="cw" type="range" min="140" max="900" step="10" value="240" aria-label="이미지 가로 폭"><output id="cwv">240px</output><button class="chip" id="cwr" type="button">초기화</button></div></div>';

  const figure = s => {
    const now = place(s.image), svg = place(s.svg);
    const doc = s.doc ? p.join(root, s.doc) : null;
    const img = (href, id) => '<img loading="lazy" decoding="async" src="' + href + '" alt="' + esc(id) + '">';
    const lk = (file, label, k) => file ? '<a href="' + rel(dir, file) + '" target="_blank" rel="noopener" data-k="' + k + '">' + label + '</a>' : '';
    let shots, links;
    if (!now) {
      const previousImage = CMP ? beforeFile(s) : null;
      const previousShot = previousImage && fs.existsSync(previousImage) ? '<a class="thumb" href="' + rel(dir, previousImage) + '">' + img(rel(dir, previousImage), s.id + ' 이전') + '</a>' : '';
      shots = previousShot + '<p>설계 예정</p>';
      links = lk(doc, '설계서', 'd');
    } else if (CMP) {
      const bp = beforeFile(s), hasPrev = bp && fs.existsSync(bp);
      const bsvg = p.join(beforeDir, s.id + '.svg'), hasBsvg = fs.existsSync(bsvg);
      shots = '<div class="cmp">' + (hasPrev ? '<div class="side"><span class="lab">이전</span><a class="thumb" data-i="0" data-v="이전" href="' + rel(dir, bp) + '">' + img(rel(dir, bp), s.id + ' 이전') + '</a></div>' : '') +
        '<div class="side now"><span class="lab">이후' + (hasPrev ? '' : ' (이전 없음)') + '</span><a class="thumb" data-i="1" data-v="이후" href="' + rel(dir, now) + '">' + img(rel(dir, now), s.id + ' 이후') + '</a></div></div>';
      links = (hasPrev ? lk(hasBsvg ? bsvg : null, '이전 SVG', 'bs') + lk(bp, '이전 이미지', 'bp') : '') + lk(svg, '이후 SVG', 's') + lk(now, '이후 이미지', 'p') + lk(doc, '설계서', 'd');
    } else {
      shots = '<a class="thumb" href="' + rel(dir, now) + '">' + img(rel(dir, now), s.id) + '</a>';
      links = lk(svg, 'SVG', 's') + lk(now, '이미지', 'p') + lk(doc, '설계서', 'd');
    }
    const size = now ? ' · ' + s.width + '×' + s.height + 'px' : '';
    const copy = '<button class="copy" type="button" data-copy="' + esc(s.id) + '" aria-label="' + esc(s.id) + ' 복사">복사</button>';
    const tier = '<span class="tag">' + esc(s.group) + '</span>';
    const kind = CMP ? '<span class="tag k-' + s.kind + '">' + s.kind + '</span>' : '';
    const variantLabel = now ? s.width + 'px<span class="sz">' + s.width + '×' + s.height + '</span>' : esc(s.title);
    const caption = s.screen
      ? '<b>' + variantLabel + copy + (tiersOf.get(keyOf(s)).size === 1 ? '' : tier) + kind + '</b><span class="fid">' + esc(s.id) + '</span>'
      : '<b>' + esc(s.id) + copy + tier + kind + '</b>' + esc(s.title) + size;
    return '<figure id="' + s.id + '" data-t="' + esc(s.group) + '" data-w="' + (s.width || '') + '"' + (CMP ? ' data-k="' + s.kind + '"' : '') + '><figcaption>' + caption + '</figcaption>' + shots + '<div class="links">' + links + '</div></figure>';
  };

  // 화면 번호(screen) 묶음: 폭만 다른 같은 화면을 한 상자에 모으고 머리에 번호·제목·구분·폭 수를 둔다.
  // screen이 없는 화면은 예전처럼 카드로 나열한다(같은 페이지에 섞여 있으면 그 자리에 카드 격자로 둔다).
  const grouped = list.some(s => s.screen), keyOf = s => s.screen || s.id;
  const tiersOf = new Map();
  for (const s of list) (tiersOf.get(keyOf(s)) || tiersOf.set(keyOf(s), new Set()).get(keyOf(s))).add(s.group);
  const anchored = new Set();
  const panels = items => {
    if (!grouped) return items.map(figure).join('');
    const order = [], at = new Map();
    for (const s of items) {
      if (!s.screen) { const last = order[order.length - 1]; if (last && last.loose) last.loose.push(s); else order.push({ loose: [s] }); continue; }
      if (!at.has(s.screen)) { at.set(s.screen, []); order.push(s.screen); }
      at.get(s.screen).push(s);
    }
    return order.map(k => {
      if (k.loose) return '<div class="sgrid loose">' + k.loose.map(figure).join('') + '</div>';
      const mine = at.get(k), tiers = [...tiersOf.get(k)];
      const variantCount = mine.filter(screen => screen.image).length;
      const pre = k.startsWith(sub.id + '-') ? sub.id + '-' : '';
      const anchor = anchored.has(k) ? '' : ' id="sn-' + esc(k) + '"';
      anchored.add(k);
      return '<section class="sng"' + anchor + ' data-sn="' + esc(k) + '"><header><span class="sid"><span class="pre">' + esc(pre) + '</span>' + esc(k.slice(pre.length)) + '</span>' +
        '<button class="copy" type="button" data-copy="' + esc(k) + '" aria-label="화면 번호 ' + esc(k) + ' 복사">복사</button><span class="stitle">' + esc(mine[0].title.replace(/ · \d+px$/, '')) + '</span>' +
        '<span class="smeta">' + (tiers.length === 1 ? esc(tiers[0]) + ' · ' : '') + '시안 ' + variantCount + '개</span></header><div class="sgrid">' + mine.map(figure).join('') + '</div></section>';
    }).join('');
  };

  const tree = arrange(sub.id, list);
  let body, toc = '';
  const groupClass = grouped ? ' grouped' : '';
  if (!tree) body = '<div class="grid' + groupClass + (CMP ? ' cmpg' : '') + '">' + panels(list) + '</div>';
  else {
    const head = (tag, name) => '<summary><' + tag + '>' + esc(name) + ' <span class="cnt"></span></' + tag + '></summary>';
    const grid = items => '<div class="grid2">' + panels(items) + '</div>';
    body = '<div class="grid sectioned' + groupClass + (CMP ? ' cmpg' : '') + '">' + tree.map((sec, i) => '<details class="sec" id="sec-' + i + '" open>' + head('h2', sec.name) +
      (sec.subs ? sec.subs.map(x => '<details class="sub" open>' + head('h3', x.name) + grid(x.items) + '</details>').join('') : grid(sec.items)) + '</details>').join('') + '</div>';
    toc = '<nav class="toc" aria-label="섹션 바로가기">' + tree.map((sec, i) => '<button class="chip" type="button" data-sec="sec-' + i + '">' + esc(sec.name) + ' <span class="cnt"></span></button>').join('') + '<span class="tocbtn"><button class="chip" type="button" id="allsec">전체 접기</button></span></nav>';
  }
  const main = '<div class="crumb">' + esc(sub.label + ' / ' + sub.parent.id + ' ' + sub.parent.name) + '</div><h1>' + esc(sub.id + ' ' + sub.name) + ' · ' + list.length + '개' + (CMP ? ' (수정 ' + cnt(s => s.kind === '수정') + '·추가 ' + cnt(s => s.kind === '추가') + '·동일 ' + cnt(s => s.kind === '동일') + ')' : '') + '</h1>' + (CMP ? '<p class="banner">임시 비교 자료입니다. 왼쪽이 이전, 오른쪽이 이후(파란 테두리)입니다. 이미지를 연 뒤 V 키로 같은 확대·위치에서 이전/이후를 번갈아 봅니다. 버전 게시 뒤 삭제합니다.</p>' : '') + toc + filters + body + '<p class="empty" id="empty" hidden>조건에 맞는 화면이 없습니다.</p>';
  fs.writeFileSync(pageFile(sub), shell(sub.id + ' ' + sub.name + ' ' + NAME, sub, dir, main + pageScript)); made++;
}

// 전체 검색 데이터와 첫 화면
const gallery = { menus: data.menus.map(m => {
  const parents = m.groups.map(g => ({ id: g.id, name: g.name, subs: g.pages.filter(x => bySub.has(x.id)).map(x => ({ id: x.id, name: x.name, n: bySub.get(x.id).length, href: rel(galleryRoot, pageFile(x)) })) })).filter(g => g.subs.length);
  return { label: m.label, parents, subs: parents.flatMap(t => t.subs) };
}), screens: data.screens.map(s => [s.id, s.title, s.group, s.width, s.page, s.screen || '']) };
fs.writeFileSync(p.join(galleryRoot, 'search-index.js'), 'window.GALLERY=' + JSON.stringify(gallery).replaceAll('<', '\\u003c') + ';');
let menu = '';
for (const m of gallery.menus) {
  menu += '<h2>' + esc(m.label) + '</h2>';
  for (const t of m.parents) menu += '<div class="crumb">' + esc(t.id + ' ' + t.name) + '</div><ul class="list">' + t.subs.map(s => '<li><a href="' + s.href + '"><b>' + esc(s.id + ' ' + s.name) + '</b> <span class="cnt">' + s.n + '개</span></a></li>').join('') + '</ul>';
}
const heading = esc(project.name + ' ' + NAME + ' ' + VERSION);
fs.writeFileSync(p.join(galleryRoot, 'index.html'), shell(project.name + ' ' + NAME, null, galleryRoot, '<h1>' + heading + '</h1><div class="crumb">하위 메뉴 하나가 한 페이지이고, 화면 번호(screen)가 있으면 페이지 안에서 화면 번호마다 한 상자에 폭별 시안을 모아 보여 줍니다. 왼쪽 메뉴에서 이동하고 검색창에서 화면 ID나 이름을 찾습니다. 단축키는 ? 키로 봅니다.</div>' + menu));
console.log(NAME + ' ' + made + '페이지 + 색인 1개, 화면 ' + gallery.screens.length + '개 -> ' + galleryRoot);
if (CMP) console.log(['수정', '추가', '동일'].map(k => k + ' ' + data.screens.filter(s => s.kind === k).length).join(', '));
if (unmatched.length) { console.log('기능 규칙에 맞지 않아 "기타"에 넣은 화면 ' + unmatched.length + '개:\n  ' + unmatched.join('\n  ')); process.exitCode = 2; }
