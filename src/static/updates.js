let fileRange, rangeRequest=0, previousSyncState=false, sourceSummary='';

const shortcuts=document.createElement('form');
shortcuts.className='rangeShortcuts';
shortcuts.setAttribute('aria-label','最近天数');
shortcuts.innerHTML=[7,14,30].map(days=>'<button type="button" data-days="'+days+'" aria-pressed="false">近 '+days+' 天</button>').join('')+
  '<label>近 <input name="days" type="number" required min="1" step="1" placeholder="N" aria-label="自定义天数"> 天</label><button type="submit">查询</button>';
$('rangeForm').before(shortcuts);

function recentStart(days){
  const start=new Date(state.today+'T12:00:00Z');
  start.setUTCDate(start.getUTCDate()-days+1);
  if(!Number.isSafeInteger(days)||days<1||!(start.getUTCFullYear()>=1))return '';
  return start.toISOString().slice(0,10);
}

function highlightRange(){
  for(const b of shortcuts.querySelectorAll('[data-days]')){
    const active=state && $('rangeEnd').value===state.today && $('rangeStart').value===recentStart(Number(b.dataset.days));
    b.setAttribute('aria-pressed',String(Boolean(active)));
  }
}

function queryRecent(days){
  if(!state)return;
  const start=recentStart(days);
  if(!start){toast('请输入有效的正整数天数');return}
  $('rangeStart').value=start;
  $('rangeEnd').value=state.today;
  $('rangeForm').requestSubmit();
}

function openChats(){
  if(!state)return;
  const latest=state.sources.filter(s=>s.kind==='微信')
    .map(s=>s.status?.match(/聊天截至 (\d{4}-\d{2}-\d{2})/)?.[1]).filter(Boolean).sort().pop();
  if(!$('originFilter').querySelector('option[value="微信"]'))$('originFilter').add(new Option('微信聊天','微信'));
  $('originFilter').value='微信';
  $('rangeStart').value=latest||recentStart(7);
  $('rangeEnd').value=latest||state.today;
  page('updates');history.replaceState(null,'','#wechat');
  $('rangeForm').requestSubmit();
}
const chatCard=$('detectWeChat').closest('.channel');
chatCard.querySelector('h2').textContent='微信聊天记录';
chatCard.querySelector('p').textContent='按发送日期查看会话原文';
const readChats=document.createElement('button');
readChats.textContent='查看聊天记录';readChats.hidden=true;
readChats.onclick=openChats;
chatCard.insertBefore(readChats,$('detectWeChat'));
const openService=document.createElement('a');
openService.href='http://127.0.0.1:8766/';
openService.textContent='复制给 AI';
$('homeSources').before(openService);
const projectLink=openService.cloneNode(true);
$('syncSources').before(projectLink);
shortcuts.onclick=e=>{
  if(e.target.dataset.days){
    shortcuts.elements.days.value='';
    queryRecent(Number(e.target.dataset.days));
  }
};
shortcuts.onsubmit=e=>{e.preventDefault();queryRecent(shortcuts.elements.days.valueAsNumber)};
$('rangeForm').oninput=highlightRange;

const syncNotice=document.createElement('small');
syncNotice.setAttribute('role','status');
syncNotice.id='syncNotice';
$('sources').before(syncNotice);
let submittingSync=false;
let syncResult='';

function renderSync(activity='正在检查数据源'){
  const busy=submittingSync||state?.running;
  for(const id of ['syncSources','homeSync']){
    const button=$(id);
    button.disabled=busy||!state?.sources.length;
    button.textContent=submittingSync?'正在启动…':busy?'同步中…':id==='syncSources'?'立即同步':'同步';
  }
  syncNotice.textContent=submittingSync?'正在启动同步…':busy?activity:syncResult;
}

function showUpdateSources(){
  if(!state)return;
  readChats.hidden=!state.sources.some(s=>s.kind==='微信');
  const names=[...new Set(state.sources.map(s=>s.kind))];
  const failed=state.sources.filter(s=>s.status?.includes('失败')).length;
  const coverage=state.sources.filter(s=>s.kind==='微信').map(s=>s.status?.match(/聊天截至 [\d-]+|等待聊天导出/)?.[0]).filter(Boolean);
  const scanning=state.running && state.sources.find(s=>s.status?.startsWith('正在'));
  const activity=scanning?scanning.kind+' · '+scanning.status:state.activity||'正在检查数据源';
  $('sourceNames').textContent=(names.join(' · ')||'还没有连接数据源')+
    (coverage.length?'（微信'+coverage.join('、')+'）':'')+
    (state.running?' · '+activity:'')+(failed?' · '+state.sources.filter(s=>s.status?.includes('失败')).map(s=>s.kind+' 上次同步失败').join('、'):'');
  if(previousSyncState&&!state.running){
    syncResult=state.last?.includes('失败')?state.last:failed?'同步结束 · '+failed+' 个来源失败，请查看下方详情':'同步完成';
    toast(syncResult);
  }
  renderSync(activity);
  if(!fileRange){
    if(location.hash==='#wechat'){openChats();return}
    $('rangeStart').value=recentStart(7);
    $('rangeEnd').value=state.today;
    highlightRange();
    fileRange={start:$('rangeStart').value,end:state.today};
    if(!$('updates').hidden)loadUpdates(0);
  }else if(!$('updates').hidden && (previousSyncState && !state.running || sourceSummary!==JSON.stringify(state.sources))){
    loadUpdates(0);
  }
  sourceSummary=JSON.stringify(state.sources);previousSyncState=state.running;
}

async function showChat(row,offset=0){
  const data=await api('wechat-day/'+row.id+'?offset='+offset);
  dialog(row.title,'<p>'+esc(row.day)+' · '+data.total+' 条消息</p>'+
    data.rows.map((r,i)=>'<div class="wxMessage"><label><input type="checkbox" data-wx-index="'+i+'"> '+esc(r.time)+'　'+esc(r.sender)+'</label><pre>'+esc(r.text)+'</pre></div>').join('')+
    '<div class="line"><select id="wxProject" aria-label="摘录所属项目">'+options('选择项目')+'</select><button id="wxSave">将选中消息摘入项目</button></div>'+
    '<div class="line"><button id="wxPrev">上一页</button><button id="wxNext">下一页</button></div>');
  $('wxSave').onclick=async()=>{
    const chosen=[...$('modalBody').querySelectorAll('[data-wx-index]:checked')].map(b=>data.rows[Number(b.dataset.wxIndex)]);
    const topic=$('wxProject').value;
    if(!topic||!chosen.length){toast('请勾选消息并选择项目');return}
    $('wxSave').disabled=true;
    try{
      if(chosen.every(r=>r.key)){
        await api('wechat-day/'+row.id+'?offset='+offset,{topic,keys:chosen.map(r=>r.key)});
      }else{
        const body=['微信摘录 · '+row.title+' [#'+row.id+']',...chosen.map(r=>r.time+' '+r.sender+'\n'+r.text)].join('\n');
        await api('capture',{topic,day:row.day,body});
      }
      $('modal').close();toast('已按消息日期存入项目');await loadUpdates(0);
    }finally{$('wxSave').disabled=false}
  };
  $('wxPrev').disabled=offset===0;$('wxNext').disabled=offset+50>=data.total;
  $('wxPrev').onclick=()=>showChat(row,offset-50);$('wxNext').onclick=()=>showChat(row,offset+50);
  $('modal').scrollTop=0;
}
$('originFilter').onchange=()=>loadUpdates(0);

async function loadUpdates(offset){
  if(!fileRange)return;
  const ticket=++rangeRequest;
  $('fileTotal').textContent='正在查询…';
  try{
    const origin=$('originFilter').value;
    const data=await api('updates?'+new URLSearchParams({...fileRange,offset,origin}));
    if(ticket!==rangeRequest)return;
    const connectedChat=state.sources.some(s=>s.kind==='微信')?['微信']:[];
    $('originFilter').replaceChildren(new Option('全部来源',''),...[...new Set([...data.origins,...connectedChat,...(origin?[origin]:[])])].map(s=>new Option(s==='微信'?'微信聊天':s,s)));
    $('originFilter').value=origin;
    $('fileTotal').textContent=data.total.toLocaleString()+' 条更新';
    $('fileResults').replaceChildren();
    for(const row of data.items){
      const entry=document.createElement('div');entry.className='updateRow';
      const file=document.createElement('div');
      const title=document.createElement('button');title.type='button';title.className='fileLink';title.textContent=row.title;
      title.onclick=async()=>{
        const item=row.id>0?await api('item/'+row.id+'?excerpt=1'):null;
        if(item?.wechat_day)return showChat(row);
        dialog(row.title,'<small>'+esc(row.origin)+' · '+esc(row.kind)+' · '+esc(row.day)+'</small>'+
          (row.path?'<p class="filePath">'+esc(row.path)+'</p>':'')+
          (row.detail?'<p>'+esc(row.detail)+'</p>':'')+
          (item?'<details class="advanced"><summary>最近一次收录的正文</summary><pre>'+esc((item.body||item.status).slice(0,4000))+'</pre></details>':'')+
          (row.downloadable?'<a href="/api/file/'+row.id+'">下载收录的原件</a>':''));
      };
      file.append(title);
      const detail=document.createElement('small');detail.textContent=row.path||row.detail||'';file.append(detail);
      const origin=document.createElement('span');origin.textContent=row.origin;
      const stamp=document.createElement('span');stamp.textContent=row.day;
      const basis=document.createElement('small');basis.textContent=row.kind;stamp.append(basis);
      entry.append(file,origin,stamp);$('fileResults').append(entry);
    }
    if(!data.total)$('fileResults').innerHTML=empty(origin==='微信'?'这段时间没有已导入的聊天记录。':'这段时间没有查到更新。');
    $('filePager').replaceChildren();
    if(data.total>50){
      for(const [name,next] of [['上一页',offset-50],['下一页',offset+50]]){
        const b=document.createElement('button');b.type='button';b.textContent=name;
        b.disabled=next<0||next>=data.total;b.onclick=()=>loadUpdates(next);$('filePager').append(b);
      }
    }
    $('timeBasis').textContent='按来源日期或同步发现日期显示，每份材料在所选时段只列一次。同步变更记录始于 '+data.tracked_since+'。';
  }catch(e){
    if(ticket===rangeRequest){$('fileTotal').textContent='查询失败';$('fileResults').textContent=e.message;$('filePager').replaceChildren()}
  }
}
$('rangeForm').onsubmit=e=>{
  e.preventDefault();
  const start=$('rangeStart').value,end=$('rangeEnd').value;
  if(!start||!end||start>end){toast('请选择有效的起止日期');return}
  fileRange={start,end};highlightRange();loadUpdates(0);
};
$('homeSources').onclick=()=>{page('settings');history.replaceState(null,'','#settings')};
async function syncSources(){
  if(submittingSync||state?.running)return;
  submittingSync=true;
  syncResult='';
  renderSync();
  try{
    const result=await api('sync',{sources_only:true});
    previousSyncState=true;
    toast(result.started===false?'已有同步任务，正在查看进度':'已启动同步');
    submittingSync=false;
    await refresh();
  }catch(error){
    submittingSync=false;
    syncResult='同步请求异常 · '+error.message;
    renderSync();
    toast(syncResult);
  }
}
$('homeSync').onclick=syncSources;
$('syncSources').onclick=syncSources;
renderSync();
document.querySelector('nav').addEventListener('click',e=>{if(e.target.dataset.page==='updates')loadUpdates(0)});
window.addEventListener('sources-loaded',showUpdateSources);
showUpdateSources();
