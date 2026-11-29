import {spawn} from 'node:child_process';
import {writeFile} from 'node:fs/promises';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
const directory=resolve('artifacts/uk-pilot-uat');
const chrome=spawn('C:/Program Files/Google/Chrome/Application/chrome.exe', ['--headless=new','--disable-gpu','--no-first-run','--remote-debugging-port=9237',`--user-data-dir=${directory}/cdp-profile`,'about:blank'],{windowsHide:true,stdio:'ignore'});
let socket;
try {
  let version;
  for(let i=0;i<60;i++){try{version=await(await fetch('http://127.0.0.1:9237/json/version')).json();break;}catch{await new Promise(r=>setTimeout(r,250));}}
  if(!version)throw new Error('Chrome debugging endpoint was not ready');
  socket=new WebSocket(version.webSocketDebuggerUrl);await new Promise((r,j)=>{socket.onopen=r;socket.onerror=j;});
  let id=0;const pending=new Map();
  socket.onmessage=event=>{const value=JSON.parse(event.data);if(value.id&&pending.has(value.id)){const [ok,bad,timer]=pending.get(value.id);clearTimeout(timer);pending.delete(value.id);value.error?bad(new Error(JSON.stringify(value.error))):ok(value.result);}};
  const send=(method,params={},sessionId)=>new Promise((ok,bad)=>{const messageId=++id;const timer=setTimeout(()=>{pending.delete(messageId);bad(new Error('CDP timeout: '+method));},15000);pending.set(messageId,[ok,bad,timer]);socket.send(JSON.stringify({id:messageId,method,params,sessionId}));});
  const target=await send('Target.createTarget',{url:'about:blank'});
  const {sessionId}=await send('Target.attachToTarget',{targetId:target.targetId,flatten:true});
  await send('Page.enable',{},sessionId);
  for(const [name,width,height,mobile] of [['desktop-final',1600,1500,false],['mobile-final',390,844,true]]){
    await send('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile},sessionId);
    await send('Page.navigate',{url:pathToFileURL(directory+'/pilot-render.html').href},sessionId);
    await new Promise(r=>setTimeout(r,1000));
    const check=await send('Runtime.evaluate',{expression:`JSON.stringify({width:innerWidth,client:document.documentElement.clientWidth,scroll:document.documentElement.scrollWidth,overflow:[...document.querySelectorAll('body *')].filter(e=>e.getBoundingClientRect().right>innerWidth+2&&e.getBoundingClientRect().width>0).slice(0,10).map(e=>({tag:e.tagName,class:e.className,right:e.getBoundingClientRect().right}))})`,returnByValue:true},sessionId);
    console.log(name,check.result.value);
    await writeFile(directory+`/pilot-${name}-metrics.json`,check.result.value);
    const capture=await send('Page.captureScreenshot',{format:'png',captureBeyondViewport:true},sessionId);
    await writeFile(directory+`/pilot-${name}.png`,Buffer.from(capture.data,'base64'));
  }
  await send('Browser.close').catch(()=>{});
} finally {if(socket)socket.close();chrome.kill();}
