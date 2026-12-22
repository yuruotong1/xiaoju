const $ = id => document.getElementById(id);
const esc = value => String(value ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
let state, recording, latest, toastTimer;
let libraryPage=0;
function toast(msg) {
  $('toast').textContent = msg; $('toast').hidden = false;
  clearTimeout(toastTimer); toastTimer = setTimeout(() => $('toast').hidden = true, 4800);
}
async function api(path, data) {
  const form = data instanceof FormData;
  const opts = data === undefined ? {} : {method:'POST',headers:form ? {'X-Shijin':'1'} : {'X-Shijin':'1','Content-Type':'application/json'},body:form ? data : JSON.stringify(data)};
  const r = await fetch('/api/'+path,opts);
  const v = await r.json(); if(!r.ok) throw Error(v.error || r.statusText); return v;
}
window.addEventListener('unhandledrejection',e => {toast(e.reason.message || '操作失败');e.preventDefault()});
function page(id,load=true) {
  document.querySelectorAll('main>section').forEach(s => s.hidden = s.id !== id);
  document.querySelectorAll('nav button').forEach(b=>b.classList.toggle('on',b.dataset.page===id));
  if(id==='library' && state && load)refresh();
}
document.querySelector('nav').onclick = e => {if(e.target.dataset.page){page(e.target.dataset.page);history.replaceState(null,'','#'+e.target.dataset.page)}};
$('make').onclick = () => page('report');
const empty = msg => '<div class="empty">'+esc(msg)+'</div>';
const options = label => '<option value="">'+label+'</option>'+state.topics.map(t=>'<option value="'+t.id+'">'+esc(t.name)+'</option>').join('');
function renderItems() {
  const f=$('filter').value, items=state.items.filter(i=>!f || String(i.topic??'none')===f);
  const pages=Math.ceil(items.length/100);
  libraryPage=Math.max(0,Math.min(libraryPage,pages-1));
  const visible=items.slice(libraryPage*100,(libraryPage+1)*100);
  $('items').innerHTML=visible.map(i=>'<div class="entry"><div><strong>'+esc(i.title)+'</strong><small>#'+i.id+' · '+esc(i.day)+' · '+esc(i.origin)+' · '+esc(state.topics.find(t=>t.id===i.topic)?.name||(i.topic===0?'参考资料':'无分类'))+' · '+esc(i.status)+'</small></div>'+(f==='none' && state.topics.length?'<select aria-label="确认所属项目" data-assign="'+i.id+'">'+options('移入项目…')+'</select>':'')+'<button data-item="'+i.id+'">查看</button></div>').join('')||empty('这里还没有材料。');
  if(pages>1){
    const nav=document.createElement('div');
    nav.className='line';
    nav.innerHTML='<button id="olderPage">上一页</button><small>'+ (libraryPage+1)+' / '+pages+'</small><button id="newerPage">下一页</button>';
    $('items').prepend(nav);
    $('olderPage').disabled=libraryPage===0;
    $('newerPage').disabled=libraryPage===pages-1;
    $('olderPage').onclick=()=>{libraryPage--;renderItems()};
    $('newerPage').onclick=()=>{libraryPage++;renderItems()};
  }
}
let refreshSequence=0;
async function refresh(config=false) {
  const sequence=++refreshSequence;
  const next=await api($('library').hidden || !$('groupPanel').hidden?'state?compact=1':'state');
  if(sequence!==refreshSequence)return;
  state=next;
  $('mode').textContent=state.ai?'● AI 整理':'● 本地摘录';
  $('today').textContent=state.today.replaceAll('-',' / ');
  for(const el of document.querySelectorAll('select.topic,#filter')){
    const prev=el.value;
    el.innerHTML=options(el.id==='reportTopic'||el.id==='filter'?'全部项目':'暂不分类')+(el.id==='filter'?'<option value="none">无分类</option><option value="0">参考资料</option>':'');
    el.value=prev;
  }
  $('topics').innerHTML=state.topics.map(t=>'<div class="entry"><div class="heading"><strong>'+esc(t.name)+'</strong><button data-mapping="'+t.id+'">绑定来源</button></div><small>'+t.count+' 份材料'+(t.updated?' · 最近整理 '+esc(t.updated):'')+'</small><p>'+esc(t.summary||'暂无已归属的进展')+'</p></div>').join('')||empty('从一个正在推进的项目开始，例如「产品评测」。');
  $('last').textContent=state.running?'正在整理…':state.last;
  $('sources').innerHTML=state.sources.map(s=>'<div class="entry"><div><strong>'+esc(s.kind)+'</strong>'+esc(s.loc)+'<br><small>'+esc(s.status)+'</small></div><button data-remove="'+s.id+'">移除</button></div>').join('');
  $('history').innerHTML=state.reports.map(r=>'<div class="entry"><button data-report="'+r.id+'">'+esc(r.title)+'</button><br><small>'+esc(r.created)+'</small></div>').join('')||empty('生成的汇报会保存在这里。');
  if(config){for(const k of ['base','model','speech','time'])$(k).value=state[k];$('noteDay').value=$('end').value=state.today}
  const count=state.uncategorized;
  $('inbox').hidden=!count;
  $('inbox').textContent='按来源归类 · '+count+' 份材料 →';
  $('scheduleLabel').textContent=state.running?'正在同步…':(state.time?'每日 '+state.time+' 自动同步':'定时整理已关闭')+(state.last?' · '+state.last:'');
  if(!state.sources.length)$('sources').innerHTML=empty('选择上方渠道，添加第一个数据源。');
  document.querySelectorAll('[data-connect]').forEach(b=>{
    const connected=state.sources.some(s=>s.kind===b.dataset.connect && s.loc==='MCP');
    b.textContent=connected?'重新授权 ↗':'连接 '+b.dataset.connect+' ↗';
  });
  const refs=(state.bindings||[]).filter(b=>b.topic===0);
  $('referenceRules').innerHTML=refs.length?'<details class="advanced"><summary>参考资料的位置 · '+refs.length+'</summary>'+refs.map(b=>'<div class="entry">'+esc(b.label)+' <button data-restore="'+b.id+'">解除绑定</button></div>').join('')+'</details>':'';
  renderItems();
  window.dispatchEvent(new Event('sources-loaded'));
}
$('filter').onchange=()=>{libraryPage=0;renderItems();groupMode($('filter').value==='none')};
let reviewGroups=[],groupLimit=40;
function drawGroups(){
  const q=$('groupQuery').value.trim().toLocaleLowerCase();
  const list=reviewGroups.filter(g=>(g.label+' '+g.origin+' '+g.samples.join(' ')).toLocaleLowerCase().includes(q));
  $('groupTotal').textContent=list.length+' 个来源位置 · '+list.reduce((sum,g)=>sum+g.count,0)+' 份待归类材料';
  $('groups').innerHTML=list.slice(0,groupLimit).map(g=>'<div class="entry"><strong>'+esc(g.label)+'</strong><small>'+esc(g.origin)+' · '+g.count+' 份 · '+esc(g.samples.join(' / '))+'</small><div class="line"><button data-item="'+g.item+'">看样例</button><button data-review="'+g.item+'">'+(g.kind==='folder'?'归类此目录':g.kind==='page'?'归类此页面':'选择归属')+'</button></div></div>').join('')||empty('没有匹配的位置。');
  if(list.length>groupLimit)$('groups').insertAdjacentHTML('beforeend','<button id="moreGroups">显示更多位置</button>');
  if($('moreGroups'))$('moreGroups').onclick=()=>{groupLimit+=40;drawGroups()};
}
async function groupMode(on){
  $('groupPanel').hidden=!on;$('items').hidden=on;
  if(on){
    $('groupTotal').textContent='正在合并同一来源的材料…';
    reviewGroups=await api('inbox-groups');drawGroups();
  }else await refresh();
}
$('groupQuery').oninput=()=>{groupLimit=40;drawGroups()};
$('individual').onclick=()=>groupMode(false);
$('groups').onclick=e=>{
  if(!e.target.dataset.review)return;
  const g=reviewGroups.find(x=>x.item===Number(e.target.dataset.review));
  const scope={folder:'含子目录中的材料',page:'含已同步的子页面',series:'含这个渠道同标题的材料',item:'仅此条材料'}[g.kind];
  dialog('确认归属','<strong>'+esc(g.label)+'</strong><p>'+scope+'。已人工确认的材料保留原归属。</p><select id="reviewTarget">'+options('选择项目')+'<option value="0">参考资料 · 不纳入汇报</option></select> <button class="primary" id="routeGroup">应用</button>');
  $('routeGroup').onclick=async()=>{
    const target=$('reviewTarget').value;
    if(target===''){toast('请选择项目或参考资料');return}
    const b=$('routeGroup');b.disabled=true;
    try{
      if(g.kind==='item')await api('assign',{id:g.item,topic:target});
      else await api('bind',{topic:target,item:g.item,kind:g.kind,key:g.key});
      $('modal').close();await refresh();await groupMode(true);toast('已应用归属');
    }finally{b.disabled=false}
  };
};
$('items').onchange=async e=>{
  if(e.target.dataset.assign && e.target.value){
    await api('assign',{id:e.target.dataset.assign,topic:e.target.value});
    await refresh();toast('已确认项目归属');
  }
};
function dialog(title,html){$('modalTitle').textContent=title;$('modalBody').innerHTML=html;$('modal').showModal()}
function mapping(topic) {
  const project=state.topics.find(t=>t.id===topic);
  const bindings=(state.bindings||[]).filter(b=>b.topic===topic);
  const list=bindings.map(b=>'<div class="entry"><small>'+esc(b.origin)+'</small><div>'+esc(b.label)+'</div><button data-unbind="'+b.id+'">解除绑定</button></div>').join('');
  dialog(project.name,'<p>绑定后，已有材料和后续更新都会归到这个项目。</p>'+list+
    '<div class="line"><button id="bindFolder">选择项目文件夹</button><button id="bindCloud">选择云端材料</button></div><div id="cloudMap"></div>'+
    '<details class="advanced"><summary>项目别名</summary><label>可用于识别标题或文件夹的专属名称<input id="aliases" placeholder="多个名称用逗号分隔"></label><button id="saveAliases">保存别名</button></details>');
  $('aliases').value=project.keywords;
  async function apply(action,data,button){
    button.disabled=true;
    try{const result=await api(action,{topic,...data});await refresh();$('modal').close();toast('已应用，'+result.changed+' 条材料调整了归属')}
    finally{button.disabled=false}
  }
  document.querySelectorAll('[data-unbind]').forEach(b=>b.onclick=()=>apply('unbind',{id:b.dataset.unbind},b));
  $('saveAliases').onclick=e=>apply('aliases',{keywords:$('aliases').value},e.currentTarget);
  $('bindFolder').onclick=async e=>{const b=e.currentTarget,{path}=await api('pick',{kind:'本地目录'});if(path)await apply('bind',{folder:path},b)};
  $('bindCloud').onclick=async()=>{
    const cloudItems=await api('cloud-materials');
    $('cloudMap').innerHTML='<label>渠道<select id="mapOrigin"><option>Notion</option><option>PLAUD</option><option>ChatGPT / AI</option></select></label><label>查找已同步的材料<input id="mapQuery" placeholder="输入标题关键词"></label><select aria-label="材料" id="mapSample"></select><div id="scopeSelect"></div>';
    async function choose(){
      const value=$('mapSample').value;
      $('scopeSelect').replaceChildren();
      if(!value)return;
      const item=await api('item/'+value);
      if(!$('mapSample') || $('mapSample').value!==value)return;
      const scopes=item.scopes;
      if(!scopes.length){$('scopeSelect').textContent='这条材料没有可复用的来源名称。';return}
      $('scopeSelect').innerHTML='<label>绑定范围<select id="scopeKey">'+scopes.map(([kind,key,label],i)=>'<option value="'+i+'">'+esc(label)+(kind==='page'?' · 页面及子页面':' · 同渠道同标题')+'</option>').join('')+'</select></label><button class="primary" id="confirmBinding">绑定到此项目</button>';
      $('confirmBinding').onclick=e=>{const [kind,key]=scopes[Number($('scopeKey').value)];return apply('bind',{item:value,kind,key},e.currentTarget)};
    }
    function search(){
      const q=$('mapQuery').value.toLocaleLowerCase();
      const found=cloudItems.filter(i=>i.origin===$('mapOrigin').value && i.title.toLocaleLowerCase().includes(q)).slice(0,80);
      $('mapSample').innerHTML='<option value="">'+(found.length?'选择一条材料':'没有匹配材料')+'</option>'+found.map(i=>'<option value="'+i.id+'">'+esc(i.title)+' · '+esc(i.day)+'</option>').join('');
      $('scopeSelect').replaceChildren();
    }
    $('mapSample').onchange=choose;$('mapOrigin').onchange=search;$('mapQuery').oninput=search;search();
  };
}
$('close').onclick=()=>$('modal').close();
$('newTopic').onclick=()=>{
  dialog('新项目','<form id="topicForm"><label>项目名称<input id="name" required autofocus></label><label>项目别名（可选）<input id="keywords" placeholder="只填写这个项目的专属简称"></label><button class="primary">创建项目</button></form>');
  $('topicForm').onsubmit=async e=>{e.preventDefault();await api('topic',{name:$('name').value,keywords:$('keywords').value});$('modal').close();await refresh()};
};
async function capture(file) {
  const form=new FormData();form.set('topic',$('captureTopic').value);form.set('day',$('noteDay').value);
  if(file)form.set('file',file,file.name);else form.set('body',$('note').value);
  await api('capture',form);
}
$('send').onclick=async()=>{await capture();$('note').value='';toast('文字已存入材料库');await refresh()};
async function upload(files) {
  let count=0;
  try{for(const file of files){$('captureMsg').textContent='正在存入 '+file.name;await capture(file);count++}}
  finally{$('captureMsg').textContent='已存入 '+count+' 份材料';$('files').value='';await refresh()}
}
$('attach').onclick=()=>$('files').click();$('files').onchange=e=>upload(Array.from(e.target.files));
for(const type of ['dragover','dragleave','drop'])$('drop').addEventListener(type,e=>{
  e.preventDefault();$('drop').classList.toggle('drag',type==='dragover');if(type==='drop')upload(Array.from(e.dataTransfer.files));
});
$('record').onclick=async()=>{
  if(recording?.state==='recording'){recording.stop();return}
  const stream=await navigator.mediaDevices.getUserMedia({audio:true});
  try{
    const rec=new MediaRecorder(stream),chunks=[];recording=rec;
    rec.ondataavailable=e=>chunks.push(e.data);
    rec.onstop=async()=>{stream.getTracks().forEach(t=>t.stop());$('record').textContent='● 录音';
      const ext=rec.mimeType.includes('mp4')?'mp4':rec.mimeType.includes('ogg')?'ogg':'webm';
      await upload([new File(chunks,'语音记录-'+Date.now()+'.'+ext,{type:rec.mimeType})]);};
    rec.start();$('record').textContent='■ 结束并存入';
  }catch(e){stream.getTracks().forEach(t=>t.stop());throw e}
};
async function openItem(id){
  const i=await api('item/'+id);
  dialog('材料 #'+i.id,'<strong>'+esc(i.title)+'</strong><label>项目<select id="editTopic">'+options('无分类')+'<option value="0">参考资料</option></select></label><label>材料日期<input type="date" id="editDay"></label><label>工作发生日期（可留空）<input type="date" id="workDay"></label><label>正文<textarea id="editBody"></textarea></label><div class="line"><button class="primary" id="saveItem">保存</button>'+(i.blob?'<a href="/api/file/'+i.id+'">下载原件</a>':'')+(/\.(mp3|wav|m4a|ogg|flac|mp4|webm)$/i.test(i.title)?'<button id="retry">重新转写</button>':'')+'</div>');
  $('editDay').value=i.day;$('editTopic').value=i.topic??'';$('workDay').value=i.workday||'';$('editBody').value=i.body;
  $('saveItem').onclick=async()=>{await api('edit',{id:i.id,topic:$('editTopic').value,day:$('editDay').value,workday:$('workDay').value,body:$('editBody').value});$('modal').close();await refresh()};
  if($('retry'))$('retry').onclick=async()=>{await api('transcribe',{id:i.id});$('modal').close();await openItem(i.id)};
}
function showReport(r){
  latest=r;
  $('preview').innerHTML='<h2>'+esc(r.title)+'</h2><pre>'+esc(r.body).replace(/\[#(\d+)\]/g,'<button data-item="$1">#$1</button>')+'</pre><div class="line"><button id="copy">复制全文</button><button id="download">导出 Markdown</button></div>';
  if(state.sources.some(s=>s.kind==='Notion' && s.loc==='MCP')){
    const button=document.createElement('button');button.textContent='存到 Notion';$('preview').querySelector('.line').append(button);
    button.onclick=()=>{dialog('保存到 Notion','<label>目标父页面链接<input id="parentPage" autofocus></label><button class="primary" id="publish">创建汇报页面</button>');
      $('publish').onclick=async()=>{const b=$('publish');b.disabled=true;try{await api('publish',{id:r.id,parent:$('parentPage').value});$('modal').close();toast('已在目标页面下创建汇报')}finally{b.disabled=false}}};
  }
  const content=r.title+'\n\n'+r.body;
  $('copy').onclick=async()=>{await navigator.clipboard.writeText(content);toast('已复制')};
  $('download').onclick=()=>{const a=document.createElement('a');a.href=URL.createObjectURL(new Blob([content],{type:'text/markdown;charset=utf-8'}));a.download=r.title+'.md';a.click();setTimeout(()=>URL.revokeObjectURL(a.href),2000)};
}
document.addEventListener('click',async e=>{
  if(e.target.dataset.restore){await api('unbind',{topic:0,id:e.target.dataset.restore});await refresh();toast('已重新计算归属')}
  if(e.target.dataset.mapping)mapping(Number(e.target.dataset.mapping));
  if(e.target.dataset.item)await openItem(e.target.dataset.item);
  if(e.target.dataset.report)showReport(await api('report/'+e.target.dataset.report));
  if(e.target.dataset.remove){await api('remove-source',{id:e.target.dataset.remove});await refresh()}
});
$('generate').onclick=async()=>{
  const b=$('generate');b.disabled=true;b.textContent='正在生成…';
  try{showReport(await api('report',{topic:$('reportTopic').value,day:$('end').value,period:$('period').value,style:$('style').value}));await refresh()}
  finally{b.disabled=false;b.textContent='生成 ↗'}
};
const hints={'本地目录':'输入本机文件夹的完整路径，包含子目录。','百度网盘':'网盘目录以 / 开头，需填写网盘令牌。也可填写已同步到本机的 Windows 文件夹。','PLAUD':'已登录官方 CLI 时填 plaud: 或 plaud:标题关键词。也可填写存放导出转写稿和录音的本机目录。','微信':'读取可访问的 SQLite 导出库。支持常见 MSG 文本消息表，或 messages 表，含唯一 id、文本 content 和 YYYY-MM-DD 格式的 date 列。','Notion':'输入已共享给集成的页面链接或页面 ID。同步该页的文字块及普通嵌套块。'};
$('kind').onchange=()=>{$('hint').textContent=hints[$('kind').value]};$('kind').onchange();
$('sourceForm').onsubmit=async e=>{e.preventDefault();await api('source',{kind:$('kind').value,loc:$('loc').value,topic:$('sourceTopic').value});$('loc').value='';await refresh()};
$('config').onsubmit=async e=>{e.preventDefault();await api('settings',Object.fromEntries(['model','base','speech','key','notion','baidu','time'].map(k=>[k,$(k).value])));$('key').value=$('baidu').value=$('notion').value='';await refresh();toast('设置已保存')};
$('sync').onclick=async()=>{await api('sync',{});$('last').textContent='正在整理…';setTimeout(()=>refresh(),350)};
$('openSources').onclick=()=>page('settings');
$('inbox').onclick=()=>{page('library',false);$('filter').value='none';$('filter').onchange()};
document.querySelectorAll('[data-connect]').forEach(b=>b.onclick=async()=>{
  b.disabled=true;
  try{location.assign((await api('connect',{kind:b.dataset.connect})).url)}finally{b.disabled=false}
});
async function connectWeChat(chooseExport){
  let accounts=(await api('wechat-detect',{})).accounts;
  if(!accounts.length){
    toast('请选择微信账号目录，里面应有 db_storage 文件夹');
    const {path}=await api('pick',{kind:'本地目录'});
    if(!path)return;
    accounts=[path];
  }
  let archive='';
  if(chooseExport){
    archive=(await api('pick',{kind:'微信导出'})).path;
    if(!archive)return;
  }
  async function connect(path){
    await api('wechat-connect',{path,export:archive});
    toast('已连接微信，正在同步');await refresh();
  }
  if(accounts.length===1)return connect(accounts[0]);
  dialog('选择要同步的微信账号',accounts.map((p,i)=>'<p><button data-account="'+i+'">'+esc(p)+'</button></p>').join(''));
  $('modalBody').querySelectorAll('[data-account]').forEach(b=>b.onclick=()=>{
    $('modal').close();return connect(accounts[Number(b.dataset.account)]);
  });
}
$('detectWeChat').onclick=()=>connectWeChat(false);
$('pickWeChatExport').onclick=()=>connectWeChat(true);
document.querySelectorAll('[data-pick]').forEach(b=>b.onclick=async()=>{
  b.disabled=true;
  try{
    const kind=b.dataset.pick,{path}=await api('pick',{kind});if(!path)return;
    await api('source',{kind,loc:path});await api('sync',{});await refresh();
    toast('已添加，正在读取材料');
  }finally{b.disabled=false}
});
$('assistantInput').onclick=()=>{
  const names=state.topics.map(t=>t.name).join('、')||'尚未设置';
  const prompt='请从当前对话及你能读取的附件中，按独立工作事项提取可核实的进展。我跟踪的项目包括「'+names+'」。每项写清做了什么、当前结果、原文明确的下一步。相同事实合并。只输出 JSON 数组，每项包含 date（事实发生日期 YYYY-MM-DD，未知填 null）、source（原文件名或对话标题；原文明确标注项目时，把项目全名放在标题前）、summary（包含能确认的项目名和事实）。不要猜测项目、日期或数据。没有进展输出空数组。';
  dialog('从 AI 带回进展','<label>把这段话交给能看到原文件的 AI<textarea id="promptText" readonly></textarea></label><button id="copyPrompt">复制提示词</button><label class="pasteLabel">粘贴 AI 的回复<textarea id="aiResult" placeholder="支持结构化回复或纯文字"></textarea></label><button class="primary" id="importReply">导入材料</button>');
  $('promptText').value=prompt;
  $('copyPrompt').onclick=async()=>{await navigator.clipboard.writeText(prompt);$('copyPrompt').textContent='已复制'};
  $('importReply').onclick=async()=>{await api('assistant-import',{text:$('aiResult').value});$('modal').close();await refresh();toast('已导入，可在材料库核对')};
};
refresh(true).then(async()=>{const linked=location.hash.match(/^#report-(\d+)$/);if(linked){page('report');showReport(await api('report/'+linked[1]))}if(['#settings','#report','#library','#desk','#updates'].includes(location.hash))page(location.hash.slice(1));const msg=new URLSearchParams(location.search).get('notice');if(msg){toast(msg);history.replaceState(null,'','/#settings')}});setInterval(()=>{if(!document.hidden && !$('modal').open)refresh()},10000);
