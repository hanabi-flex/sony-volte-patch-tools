// 화면 보호 검사와 비교용 백업.
//   node tools/check.cjs backup <변경 목록.json | 화면 ID...>   수정 전 화면을 .checks/비교 묶음/<다음 버전>/이전 화면에 복사
//   node tools/check.cjs check                                  현재 화면 등록과 파일을 검사
//   node tools/check.cjs seal                                   현재 상태를 locks/<버전>.json에 기록(기존 파일은 덮어쓰지 않음)
//   node tools/check.cjs verify <locks/이전.json> [변경 목록.json]  승인한 화면 밖의 변경이 없는지 확인
//   node tools/check.cjs compare-dirs <원본> <사본>              보관본의 파일 목록, 크기, SHA-256 대조
// 변경 목록 형식: {"version":"v0.2","modify":["ID"],"add":["ID"],"remove":["ID"]}
const fs = require('fs'), p = require('path'), crypto = require('crypto');
const root = p.dirname(__dirname);
const [cmd, ...args] = process.argv.slice(2);
const readJson = f => JSON.parse(fs.readFileSync(f, 'utf8'));
const project = readJson(p.join(root, 'project.json'));
const data = readJson(p.join(root, project.screens));
const sha = f => crypto.createHash('sha256').update(fs.readFileSync(f)).digest('hex');
const hashOf = f => f && fs.existsSync(p.join(root, f)) ? sha(p.join(root, f)) : null;

function state() {
  const screens = {};
  const pages = new Set(data.menus.flatMap(menu => menu.groups.flatMap(group => group.pages.map(page => page.id))));
  for (const s of data.screens) {
    if (!/^[A-Za-z0-9._-]+$/.test(s.id)) throw Error('화면 ID 형식 오류: ' + s.id);
    if (s.screen !== undefined && (typeof s.screen !== 'string' || !/^[A-Za-z0-9._-]+$/.test(s.screen))) {
      throw Error(s.id + ': screen(화면 번호)에는 영문, 숫자, . _ - 만 씁니다');
    }
    if (screens[s.id]) throw Error('화면 ID 중복: ' + s.id);
    if (!pages.has(s.page)) throw Error(s.id + ': menus에 없는 page');
    if (!data.groups.includes(s.group)) throw Error(s.id + ': groups에 없는 group');
    if (s.status && !['planned', 'draft', 'reviewed'].includes(s.status)) throw Error(s.id + ': 알 수 없는 설계 상태');
    const image = hashOf(s.image);
    if (s.status === 'planned') {
      if (s.image || s.svg || s.width != null || s.height != null) throw Error(s.id + ': 예정 화면은 이미지와 크기를 비워 주세요');
    } else {
      if (!image) throw Error(s.id + ': 이미지 없음 ' + s.image);
      if (!Number.isFinite(s.width) || s.width <= 0 || !Number.isFinite(s.height) || s.height <= 0) throw Error(s.id + ': 이미지 크기를 입력하세요');
    }
    if (s.svg && !hashOf(s.svg)) throw Error(s.id + ': SVG 없음 ' + s.svg);
    if (s.doc && !hashOf(s.doc)) throw Error(s.id + ': 설계서 없음 ' + s.doc);
    screens[s.id] = { image, svg: hashOf(s.svg), meta: JSON.stringify(s) };
  }
  const protectedFiles = {};
  for (const f of project.protected || []) {
    if (!hashOf(f)) throw Error('보호 파일 없음: ' + f);
    protectedFiles[f] = hashOf(f);
  }
  return { version: project.version, screens, protectedFiles };
}

function walk(dir, base = dir, found = new Map()) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = p.join(dir, e.name);
    if (e.isDirectory()) walk(full, base, found);
    else found.set(p.relative(base, full).split(p.sep).join('/'), fs.statSync(full).size + ':' + sha(full));
  }
  return found;
}

if (cmd === 'check') {
  const current = state();
  const planned = data.screens.filter(screen => screen.status === 'planned').length;
  console.log('등록 검사 통과: 화면 ' + Object.keys(current.screens).length + '개, 설계 예정 ' + planned + '개, 시안 ' + (data.screens.length - planned) + '개');
} else if (cmd === 'seal') {
  const file = p.join(root, 'locks', project.version + '.json');
  fs.mkdirSync(p.dirname(file), { recursive: true });
  fs.writeFileSync(file, JSON.stringify(state(), null, 1), { flag: 'wx' });
  console.log('기준 기록: ' + file);
} else if (cmd === 'verify') {
  if (!args[0]) throw Error('기준 파일을 지정하세요: node tools/check.cjs verify locks/<버전>.json [변경 목록.json]');
  const base = readJson(p.resolve(args[0])), now = state();
  const chg = args[1] ? readJson(p.resolve(args[1])) : {};
  if (chg.version && chg.version !== now.version) throw Error('변경 목록과 프로젝트 버전이 다릅니다');
  const allow = k => new Set(chg[k] || []);
  const modify = allow('modify'), add = allow('add'), remove = allow('remove'), errors = [];
  for (const [id, was] of Object.entries(base.screens)) {
    const is = now.screens[id];
    if (!is) { if (!remove.has(id)) errors.push('승인 없이 제거: ' + id); continue; }
    const same = JSON.stringify(was) === JSON.stringify(is);
    if (!same && !modify.has(id)) errors.push('승인 없이 변경: ' + id);
    if (same && modify.has(id)) errors.push('수정 목록에 있으나 변경 없음: ' + id);
  }
  for (const id of Object.keys(now.screens)) if (!base.screens[id] && !add.has(id)) errors.push('승인 없이 추가: ' + id);
  for (const id of add) if (!now.screens[id] || base.screens[id]) errors.push('추가 목록과 다름: ' + id);
  for (const id of remove) if (now.screens[id]) errors.push('제거 목록에 있으나 남아 있음: ' + id);
  const allowedProtected = allow('protected');
  for (const [f, h] of Object.entries(base.protectedFiles)) if (now.protectedFiles[f] !== h && !allowedProtected.has(f)) errors.push('보호 파일 변경 또는 목록에서 빠짐: ' + f);
  if (errors.length) { console.log(errors.join('\n')); console.log('검사 실패 ' + errors.length + '건'); process.exit(1); }
  console.log(base.version + ' -> ' + now.version + ': 화면 ' + Object.keys(now.screens).length + '개, 추가 ' + add.size + ', 수정 ' + modify.size + ', 제거 ' + remove.size + ', 보호 파일 ' + Object.keys(base.protectedFiles).length + '개 확인. 검사 통과');
} else if (cmd === 'backup') {
  if (!args.length) throw Error('변경 목록 파일이나 화면 ID를 지정하세요');
  let ids = args, version = null;
  if (args.length === 1 && args[0].endsWith('.json')) { const c = readJson(p.resolve(args[0])); ids = [...(c.modify || []), ...(c.remove || [])]; version = c.version; }
  const dir = p.join(root, '.checks', '비교 묶음', version || '작업 중', '이전 화면');
  fs.mkdirSync(dir, { recursive: true });
  let n = 0;
  for (const id of ids) {
    const s = data.screens.find(x => x.id === id);
    if (!s) throw Error('screens.json에 없는 화면 ID: ' + id);
    const record = p.join(dir, id + '.json');
    if (!fs.existsSync(record)) {
      fs.writeFileSync(record, JSON.stringify(s, null, 2) + '\n', { flag: 'wx' });
      n++;
    }
    for (const f of [s.image, s.svg]) {
      if (!f) continue;
      const to = p.join(dir, id + p.extname(f));
      if (!fs.existsSync(to)) { fs.copyFileSync(p.join(root, f), to); n++; }
    }
  }
  console.log('백업 ' + n + '개 파일 -> ' + dir + ' (이미 있는 파일은 유지)');
} else if (cmd === 'compare-dirs') {
  const [a, b] = args.map(x => walk(p.resolve(x)));
  if (!b) throw Error('폴더 두 개를 지정하세요');
  const diff = [...new Set([...a.keys(), ...b.keys()])].filter(k => a.get(k) !== b.get(k));
  if (diff.length) { console.log(diff.join('\n')); console.log('불일치 ' + diff.length + '개'); process.exit(1); }
  console.log('일치: 파일 ' + a.size + '개');
} else {
  console.log('사용: node tools/check.cjs check|backup|seal|verify|compare-dirs (파일 머리말 참고)');
  process.exit(1);
}
