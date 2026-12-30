// WinUI 시안(design/WinUI 시안/<페이지>/<화면 ID>.html)을 Chrome 헤드리스로 렌더링한다.
// 사용: node tools/render-winui.cjs [--out 폴더] [--dark] [--lint] [화면 ID ...]   (ID가 없으면 전체)
const fs=require('fs'),p=require('path'),{execFile}=require('child_process'),{pathToFileURL}=require('url'),os=require('os');
const root=p.resolve(__dirname,'..'),src=p.join(root,'design','WinUI 시안');
const chrome=[process.env.CHROME,'C:/Program Files/Google/Chrome/Application/chrome.exe','C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'].find(x=>x&&fs.existsSync(x));
const a=process.argv.slice(2),opt=n=>{const i=a.indexOf(n);if(i<0)return null;return a.splice(i,1)&&true};
let out=p.join(root,'screens','images');const oi=a.indexOf('--out');if(oi>=0){out=p.resolve(a[oi+1]);a.splice(oi,2)}
const dark=opt('--dark'),lintOnly=opt('--lint'),ids=new Set(a);
const files=[];for(const d of fs.readdirSync(src)){const dir=p.join(src,d);if(d==='공통'||!fs.statSync(dir).isDirectory())continue;for(const f of fs.readdirSync(dir))if(/^V\d\d-\d\d-\d\d\d\.html$/.test(f)&&(!ids.size||ids.has(f.slice(0,-5))))files.push(p.join(dir,f))}
fs.mkdirSync(out,{recursive:true});let bad=0,i=0;const run=(args)=>new Promise(r=>execFile(chrome,args,{maxBuffer:1<<26,timeout:60000},(e,so)=>r(so||'')));
async function one(f,n){const id=p.basename(f,'.html'),url=pathToFileURL(f).href+(dark?'?dark':''),prof=p.join(os.tmpdir(),'winui-render-'+process.pid+'-'+n);
 const base=['--headless=new','--disable-gpu','--hide-scrollbars','--window-size=1024,576','--force-device-scale-factor=2','--user-data-dir='+prof,'--virtual-time-budget=3000'];
 const dom=await run([...base,'--dump-dom',url]);const m=dom.match(/<script type="application\/json" id="lint">([\s\S]*?)<\/script>/);
 let l=m?JSON.parse(m[1]):['검사 결과 없음'];if(l.length){bad++;console.log(id+'\n  '+l.join('\n  '))}
 if(!lintOnly){const o=p.join(out,id+'.png');await run([...base,'--screenshot='+o,url]);if(!fs.existsSync(o)){bad++;console.log(id+': 이미지 없음')}}
 fs.rmSync(prof,{recursive:true,force:true})}
(async()=>{const q=files.map((f,n)=>[f,n]);await Promise.all(Array.from({length:4},async()=>{while(q.length){const [f,n]=q.shift();await one(f,n)}}));console.log(`시안 ${files.length}개${lintOnly?' 검사':' 렌더링'}, 배치 문제 ${bad}개`);process.exitCode=bad?1:0})();
