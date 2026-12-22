"""Local-only project views. Source records and their old classifications stay untouched."""
import argparse
from collections import defaultdict
from datetime import datetime, timedelta
from hashlib import sha256
import html
import json
import os
from pathlib import Path
import re
import sqlite3
import sys
import tempfile
import unicodedata
import uuid

HERE = Path(__file__).resolve().parent
DOC = re.compile(r"\.(?:docx?|pptx?|xlsx?|pdf|md|txt|wps|et|csv|rtf|xmind|vsdx|drawio)$", re.I)
DAY = re.compile(r"\d{4}-\d\d-\d\d$")
GENERIC = {'工作','智能体','测试','方案','月报','周报','会议','开发','管理','报告','项目','文档','标准','平台','记录','总结','材料','工作记忆','chatgpt','微信','ai','人工智能','大模型'}
DEFAULTS = {}  # Project aliases are configured in the desktop app.
START, END = '<!-- shijin:begin ', '<!-- shijin:end -->'

def clean(s):
    return ' '.join(str(s or '').split())

def norm(s):
    return re.sub(r'[\s·_-]', '', unicodedata.normalize('NFKC', clean(s)).casefold())

def md(s):
    return re.sub(r'([\\\[\]*_~|<>#' + chr(96) + r'])', r'\\\1', clean(s))

def key(s):
    return sha256(s.encode()).hexdigest()[:24]

def read(p, default):
    return json.loads(p.read_text('utf-8-sig')) if p.exists() else default

def write(p, text):
    if p.exists() and p.read_text('utf-8-sig') == text:
        return
    f = tempfile.NamedTemporaryFile('w',encoding='utf-8-sig', dir=p.parent, delete=False)
    try:
        with f:
            f.write(text)
        os.replace(f.name, p)
    finally:
        Path(f.name).unlink(missing_ok=True)

def publish(p, title, body):
    # Never replace a Markdown file with missing markers or edited generated text.
    old = p.read_text('utf-8-sig') if p.exists() else '# '+md(title)+'\n\n## 我的笔记\n\n'
    left, start, right = old.partition(START)
    if p.exists():
        check, sep, right = right.partition(' -->\n')
        block, end, right = right.partition(END)
        if not (start and sep and end and key(block)==check and START not in right):
            return False
    else:
        right = '\n'
    body = body.strip()+'\n'
    write(p, left+START+key(body)+' -->\n'+body+END+right)
    return True

def evidence(ts,rel,digest):
    delta = datetime.fromisoformat(ts)-datetime.min
    ticks = ((delta.days*86400+delta.seconds)*1000000+delta.microseconds)*10
    return sha256(f'{ticks}|{rel}|{digest}'.encode()).hexdigest()[:32].upper()

def scan(root, db):
    # Only inspect newly appended metadata. No image decoding or clipboard text.
    seen = 0
    for day in root.iterdir():
        if not DAY.fullmatch(day.name):
            continue
        f = day/'工作记录'/'时间线.tsv'
        if not f.is_file():
            continue
        size = f.stat().st_size
        old = db.execute('select off from cursors where day=?',(day.name,)).fetchone()
        off = old[0] if old else 0
        if off > size:
            off = 0
            db.execute('delete from events where day=?',(day.name,))
        if size==off:
            continue
        with f.open('rb') as stream:
            stream.seek(off)
            batch={}
            while True:
                b = stream.readline()
                if not b.endswith(b'\n'):
                    break
                off += len(b)
                row=b.decode('utf-8-sig',errors='replace').rstrip('\r\n').split('\t')
                if len(row)!=6:
                    continue
                ts,label,title,kind,rel,digest=row
                if kind not in ('主动放入','文件','画面'):
                    continue
                if kind=='画面':
                    title = re.split(r'\s+[-—]\s+(?:Microsoft|WPS|Word|Excel|PowerPoint)',title,flags=re.I)[0]
                    if not DOC.search(title) or label=='浏览网页':
                        continue
                else:
                    title=Path(rel).name
                if not title or title.startswith(('~$','.')) or not ts.startswith(day.name):
                    continue
                try:
                    eid=evidence(ts,rel,digest)
                except ValueError:
                    continue
                seen+=1
                group=(kind,title) if kind=='画面' else (kind,rel)
                batch[group]=(day.name,ts,eid,kind,title[:220],rel)
            db.executemany('insert or replace into events values (?,?,?,?,?,?)',batch.values())
        db.execute('insert or replace into cursors values (?,?)',(day.name,off))
    return seen

def family(title):
    stem=DOC.sub('',title)
    s=re.sub(r'(?i)(?:[\s_-]*(?:[（(]\d+[）)]|v\d+(?:\.\d+)*|20\d{6}|副本|修订版|最终版))+$','',stem)
    return norm(s if len(s)>=4 else stem)

def notion_notes(body):
    if '<content>' not in body:
        return []
    text=body.split('<content>',1)[1].split('</content>',1)[0]
    heading='项目记录'
    result=[]
    for line in text.splitlines():
        s=clean(re.sub(r'<date start="([\d-]+)"[^>]*>',r'\1',line))
        if s.startswith('#'):
            heading=s.lstrip('# ').strip()
            if heading=='支持文件':
                break
            continue
        if not s or '<' in s or 'http' in s or s.startswith(('概述任务','- [ ]','---','![')) or len(s)<10:
            continue
        result.append((heading, html.unescape(s[:280])+('…' if len(s)>280 else '')))
    return result[:8]

def rule(title, path, projects, tag=''):
    text=norm(title)
    folders=[norm(p) for p in path.parent.parts] if path else []
    hits={}
    for p in projects:
        for raw in [p['name']]+p['terms']:
            term=norm(raw)
            if term in GENERIC or len(term)<2:
                continue
            if term in folders or (path and len(term)>=4 and any(f.startswith(term) for f in folders)):
                hits[p['id']]='目录 · '+raw
            if term in text and (len(term)>=3 or norm(DOC.sub('',title))==term or
                                 re.search(r'(?<![\w])'+re.escape(raw)+r'(?![\w])',title,re.I)):
                hits[p['id']]='标题 · '+raw
            if term==norm(tag):
                hits[p['id']]='对话原文 · '+raw
    return hits

def useful(title):
    return not re.search(r'(?i)^(?:[a-f\d]{18,}|(?:截图|图片|录音|视频)?[\s\d_-]+(?:（已恢复）)?(?:\..*)?|(?:readme|license|requires|requirements|sources|top_level|dependency_links|entry_points)\.(?:txt|md))$|密码|登录凭据|密钥|验证码|账号密码',title)

def local_sources(root, db, edits):
    hidden=set(edits.get('Hidden',[]))
    shown=set()
    for day,ts,eid,kind,title,rel in db.execute('select * from events order by ts desc'):
        if kind=='画面' and title in shown:
            continue
        if eid in hidden:
            continue
        base=root/day
        f=(base/'工作记录'/rel).resolve()
        if not f.is_relative_to(base) or not f.is_file():
            continue
        if kind=='画面':
            shown.add(title)
        yield dict(title=title,day=day,kind='打开文档' if kind=='画面' else '收集文件',url=f.as_uri(),identity=eid)
    for d in root.iterdir():
        if DAY.fullmatch(d.name):
            for f in d.iterdir():
                if f.is_file() and not f.name.startswith(('~$','.')) and not f.name.endswith('.partial'):
                    if not db.execute("select 1 from events where day=? and title=? and kind!='画面'",(d.name,f.name)).fetchone():
                        yield dict(title=f.name,day=d.name,kind='收集文件',url=f.as_uri(),identity=str(f))
    folder=root/'工作记忆'
    for k,n in edits.get('Notes',{}).items():
        if n.get('Archived') or not n.get('Name'):
            continue
        yield dict(title=n['Name'],kind='工作记录',day='',identity=k,note=n)
    last=read(folder/'对话接续.json',{})
    if last.get('Status')=='ready' and last.get('Name') and len(last.get('Ids') or [])>=2:
        excerpt=clean(last.get('Body'))[:150] if last.get('Project') else ''
        if re.search(r'密码|口令|验证码|密钥|https?:|[0-9]{7}|@',excerpt,re.I):
            excerpt=''
        card={k:last.get(k) for k in ('Time','Name','Ids','Project')}
        card['thought']=excerpt
        db.execute('insert or replace into dialogue values (?,?)',(str(last['Time']),json.dumps(card,ensure_ascii=False)))
    for (data,) in db.execute('select data from dialogue order by t desc'):
        card=json.loads(data)
        if hidden.intersection(card['Ids']):
            continue
        day=(datetime.min+timedelta(microseconds=card['Time']//10)).date().isoformat()
        if not DAY.fullmatch(day):
            continue
        yield dict(title=card['Name'],day=day,kind='对话主题',tag=card.get('Project') or '',detail=card.get('thought',''),identity=str(card['Time']))
    for row in read(folder/'自动整理.json',[]):
        if not row.get('FromDocument') or not row.get('Sources') or hidden.intersection(row['Sources']):
            continue
        day=(datetime.min+timedelta(microseconds=row['LastTicks']//10)).date().isoformat()
        yield dict(title=row['Subject'],day=day,kind='文档摘要',detail=clean(row['Summary'])[:150],identity=row['Key'])

def indexed(c,cutoff):
    bindings={k.replace('-',''):str(i) for k,i in c.execute(
        "select key,topic from bindings where origin='Notion' and kind='page'")}
    for origin,ident,title,day,body in c.execute("""select origin,identity,title,day,
           case when origin='Notion' then body else '' end from items where origin in ('PLAUD','Notion')"""):
        page=ident.split('/')[-1].replace('-','')
        link='https://www.notion.so/'+page if origin=='Notion' and re.fullmatch('[a-fA-F0-9]{32}',page) else ''
        bound=bindings.get(page) if link else None
        if not bound and day<cutoff:
            continue
        yield dict(title=title,kind=origin,day=day,identity=ident,url=link,
                   bound=bound,quotes=notion_notes(body) if bound else [])
    for path,title,day in c.execute("""select path,name,day from fs_files
              where origin='本地目录' and day>=? order by day desc""",(cutoff,)):
        if not DOC.search(title) or not useful(title) or title.startswith(('~$','.')) or path.startswith('\\\\'):
            continue
        f=Path(path)
        if f.is_absolute() and f.is_file() and not any(s.lower() in ('node_modules','.git','__pycache__','site-packages') for s in f.parts):
            yield dict(title=title,day=day,kind='本地文件',path=f,url=f.as_uri(),identity=path)

def project_body(rows):
    areas=defaultdict(list)
    for r in rows:
        if r['kind']=='打开文档':
            continue
        title=md(r['title'])
        link='['+title+']('+r['url']+')' if r.get('url') else title
        foot=' · '+md(r['kind'])+' '+md(r['day'])
        if r.get('bound'):
            areas['项目主页'].append(link+foot)
            for section,quote in r['quotes']:
                areas['项目记录摘录'].append('**'+md(section)+'**　'+md(quote)+'　[原页]('+r['url']+')')
            continue
        if r.get('note'):
            for k,h in [('Next','下次接着做'),('Progress','工作进展'),('Decision','已记录的决定')]:
                if r['note'].get(k) and not (k=='Next' and r['note'].get('Closed')):
                    areas[h].append('**'+title+'**　'+md(r['note'][k]))
            if not any(r['note'].get(k) for k in ('Next','Progress','Decision')):
                areas['相关事项'].append(title)
            continue
        group={'收集文件':'收集的文件','对话主题':'讨论过的主题',
               '正文对比':'文档变化','表格核对':'文档变化',
               '文档摘要':'文档内容摘录 · AI 提取，待核实','PLAUD':'会议线索'}.get(r['kind'],'相关资料')
        extra=('　'+md(r['detail'])) if r.get('detail') else ''
        if r.get('more'):
            extra+='　另有 '+str(len(r['more']))+' 份同名或相近材料'
        areas[group].append(link+extra+foot+' · '+md(r['why']))
        for other in r.get('more',[]):
            areas[group].append('  - ['+md(other['title'])+']('+other['url']+') · '+md(other['day']))
    out=[]
    for name in ('下次接着做','工作进展','已记录的决定','文档变化','项目记录摘录','相关事项','讨论过的主题',
                 '文档内容摘录 · AI 提取，待核实','会议线索','收集的文件','相关资料','项目主页'):
        if areas[name]:
            out.append('## '+name+'\n\n'+'\n'.join(s if s.startswith('  - ') else '- '+s for s in dict.fromkeys(areas[name])))
    if not out:
        out.append('还没有明确关联的材料。可在拾进中添加专属词或选择项目目录。')
    return '\n\n'.join(out)

def group(rows):
    merged={}
    for row in sorted(rows,key=lambda r:r['day'],reverse=True):
        typ=row['kind']
        # A title seen on screen is not a file revision.
        groupkey=(typ, family(row['title']),Path(row['title']).suffix.lower(),
                  str(row['path'].parent) if row.get('path') else '') if typ in ('本地文件','打开文档','收集文件','对话主题') else row['key']
        if groupkey not in merged:
            merged[groupkey]=row
        elif typ in ('本地文件','收集文件') and merged[groupkey]['url']!=row['url']:
            merged[groupkey].setdefault('more',[]).append(row)
    return list(merged.values())

def focus_spec(value,projects):
    text=clean(value).strip('。 .')
    text=re.sub(r'^(?:请|帮我|我想|我希望|持续|最近|重点|关注|跟进|跟踪|一下|记录|\s)+','',text)
    found=sorted((p for p in projects.values() if text.startswith(p['name']) and
                  re.match(r'^(?:$|的|最近|最新|进展|，|,|：|:|方面|\s)',text[len(p['name']):])),key=lambda p:-len(p['name']))
    name=found[0]['name'] if found else re.split(r'[，,：:。；;]|的(?=.{2,})|(?:最近|最新|进展情况)',text,1)[0].strip()
    name=re.sub(r'(?:项目进展|工作进展|进展)$','',name).strip()
    if len(norm(name))<2 or norm(name) in GENERIC or len(name)>55 or len(text)>120:
        raise ValueError('开头写一个具体名称，例如“春季发布会的客户反馈”。')
    return name,text

def digest(p,items):
    # Keep confirmed progress and material activity distinct.
    facts=[]
    for r in items:
        day=r['day']
        if r['kind']=='打开文档':
            continue
        if r.get('note'):
            n=r['note']
            s=n.get('Progress') or n.get('Decision') or (not n.get('Closed') and n.get('Next'))
            if s:
                facts.append((day,'工作记录',s))
        elif r.get('quotes'):
            for _,s in r['quotes']:
                facts.append((day,'Notion',re.sub(r'^20\d\d[年/-]\d{1,2}[月/-]\d{1,2}日?[：:，, ]*','',s)))
        elif r.get('derived'):
            facts.append((day,r['kind'],r['title']+' · '+r['detail']))
        elif r.get('detail'):
            facts.append((day,r['kind'],r['detail']))
    if not facts:
        return dict(latest='',brief='',summary='',origin='')
    terms=[t for t in re.split(r'[的、与和，,：:；;。 ]+',p.get('focus','')[len(p['name']):]) if len(t)>1]
    day,origin,s=max(facts,key=lambda v:(v[0] or '9999',any(t in v[2] for t in terms)))
    brief=clean(s)
    if origin=='Notion':
        phrases=re.split(r'[。；，]',brief)
        brief=next((phrase for phrase in phrases if len(phrase)>=7 and any(t in phrase for t in terms)),phrases[0])
        if len(brief)<16 and len(phrases)>1 and brief==phrases[0]:
            brief+='，'+phrases[1]
    return dict(latest=day,origin=origin,brief=brief,summary=' · '.join(filter(None,[day,origin,clean(s)])))

def review(db,p,rows):
    previous=db.execute('select viewed,current,updated from views where id=?',(p['id'],)).fetchone()
    before,current,updated=(json.loads(previous[0]),json.loads(previous[1]),previous[2]) if previous else ({},{},'')
    now={}
    news=[]
    for r in rows:
        typ=r['kind']
        k=r['key']
        # A title, file timestamp or screen event is not project progress.
        note=r.get('note') or {}
        text=note.get('Progress') or note.get('Decision') or (not note.get('Closed') and note.get('Next'))
        if not text and r.get('quotes'):
            text=r['quotes'][0][1]
        if not text:
            text=r.get('detail')
        if typ=='打开文档' or not clean(text) or norm(text)==norm(r['title']):
            continue
        revision=''
        sig=key(json.dumps([r['day'],r['title'],r.get('detail'),r.get('note'),r.get('quotes'),revision],sort_keys=True))
        now[k]=sig
        if not previous or before.get(k)==sig:
            continue
        verb='更新' if k in before else '新增'
        name={'对话主题':'讨论','正文对比':'版本对比'}.get(typ,typ)
        news.append((r['day'],verb+name+' · '+clean(text)[:155]))
    if previous and any(current.get(k)!=v for k,v in now.items()):
        updated=datetime.now().isoformat(timespec='seconds')
    state=json.dumps(now,sort_keys=True)
    db.execute('insert or replace into views values (?,?,?,?)',(p['id'],json.dumps(before) if previous else state,state,updated))
    p.update(changes=[s for _,s in sorted(news,key=lambda x:x[0],reverse=True)],stamp=key(state),updated=updated)

def highlights(rows):
    progress=[]
    ideas=[]
    for r in rows:
        note=r.get('note',{})
        if note.get('Progress'):
            progress.append(clean(note['Progress']))
        if note.get('Next') and not note.get('Closed'):
            ideas.append('下一步 · '+clean(note['Next']))
        if r.get('derived'):
            progress.append(r['kind']+' · '+r['title']+' · '+r['detail'][:135])
        if r['kind']=='文档摘要' and r.get('detail'):
            progress.append('材料要点（AI 提取） · '+r['detail'])
        if r['kind']=='对话主题' and r.get('detail'):
            ideas.append('对话思路（AI 提取） · '+r['detail'])
        if r.get('quotes'):
            progress.append('Notion 摘录 · '+r['quotes'][0][1])
    return list(dict.fromkeys(progress))[:2]+list(dict.fromkeys(ideas))[:2]

def update(root,source,action=None,diffs=()):
    root=root.resolve()
    folder=root/'项目记忆'
    folder.mkdir(parents=True,exist_ok=True)
    state=root/'工作记忆'
    state.mkdir(exist_ok=True)
    db=sqlite3.connect(state/'项目索引.sqlite',timeout=12)
    c=None
    try:
        db.executescript("""
        create table if not exists cursors(day text primary key,off integer);
        create table if not exists events(day text,ts text,id text primary key,kind text,title text,rel text);
        create index if not exists doc on events(day,title);
        create table if not exists dialogue(t text primary key,data text);
        create table if not exists diffs(id text primary key,data text);
        create table if not exists settings(id text primary key, value text);
        create table if not exists choices(id text primary key, project text);
        create table if not exists coverage(start text);
        create table if not exists refreshed(id integer primary key,at text);
        create table if not exists views(id text primary key,viewed text,current text,updated text);
        begin immediate;
        """)
        projects={}
        if not db.execute('select 1 from coverage').fetchone():
            db.execute('insert into coverage values (?)',((datetime.now()-timedelta(days=90)).date().isoformat(),))
        cutoff=db.execute('select start from coverage').fetchone()[0]
        if source.is_file():
            c=sqlite3.connect(source.resolve().as_uri()+'?mode=ro',uri=True,timeout=4)
            c.execute('pragma query_only=on')
            for i,n in c.execute('select id,name from topics order by id'):
                projects[str(i)]=dict(id=str(i),name=n,terms=DEFAULTS.get(n,[]),directory='')
        for pid,value in db.execute('select * from settings'):
            projects[pid]=json.loads(value)
        action=action or {}
        chosen=action.get('id','')
        if action.get('op')=='view':
            record=db.execute('select current from views where id=?',(chosen,)).fetchone()
            if record and key(record[0])==action.get('stamp'):
                db.execute('update views set viewed=current where id=?',(chosen,))
        elif action.get('op')=='resume' and chosen in projects:
            projects[chosen]['paused']=False
            db.execute('insert or replace into settings values (?,?)',(chosen,json.dumps(projects[chosen])))
        elif action.get('op')=='focus':
            name,text=focus_spec(action['text'],projects)
            if chosen and projects[chosen]['name']!=name:
                raise ValueError('请保留方向名称，另一个项目可以单独新建。')
            chosen=next((i for i,p in projects.items() if norm(p['name'])==norm(name)),uuid.uuid4().hex[:10])
            p=projects.setdefault(chosen,dict(id=chosen,name=name,terms=[],directory=''))
            p.update(focus=text,paused=False)
            db.execute('insert or replace into settings values (?,?)',(chosen,json.dumps(p)))
        elif action.get('op')=='pause':
            projects[chosen]['paused']=True
            db.execute('insert or replace into settings values (?,?)',(chosen,json.dumps(projects[chosen])))
        elif action.get('op')=='save':
            name=clean(action['name'])
            if chosen:
                name=projects[chosen]['name']
            if not chosen and (len(norm(name))<2 or len(name)>55 or any(norm(name)==norm(p['name']) for p in projects.values())):
                raise ValueError('请填写 2 至 55 个字的方向名称，避免与已有方向重名。')
            directory=action.get('directory','').strip().strip('"')
            if directory and (directory.startswith('\\\\') or not Path(directory).is_absolute() or not Path(directory).is_dir() or Path(directory).parent==Path(directory)):
                raise ValueError('请选择一个能访问的本机项目文件夹。')
            terms=[s.strip() for s in re.split(r'[，,、;；\n]',action.get('terms','')) if s.strip()]
            if any(len(norm(t))<2 or norm(t) in GENERIC for t in terms):
                raise ValueError('请用项目专属词，避开“测试”“智能体”等通用词。')
            chosen=chosen or uuid.uuid4().hex[:10]
            projects.setdefault(chosen,dict(id=chosen,name=name)).update(terms=terms,directory=directory)
            db.execute('insert or replace into settings values (?,?)',(chosen,json.dumps(projects[chosen])))
        elif action.get('op')=='pin':
            if chosen not in projects and chosen not in ('-',''):
                raise ValueError('请选择已有方向。')
            if chosen:
                db.execute('insert or replace into choices values (?,?)',(action['item'],chosen))
            else:
                db.execute('delete from choices where id=?',(action['item'],))
        projects={i:p for i,p in projects.items() if not p.get('paused')}
        pins=dict(db.execute('select * from choices'))
        seen=scan(root,db)
        edits=read(state/'整理记录.json',{})
        rows=list(local_sources(root,db,edits))
        if c:
            rows.extend(indexed(c,cutoff))
        warnings=[]
        # Picking a folder also covers files not yet in the old service index.
        paths={r['path'] for r in rows if r.get('path')}
        for p in projects.values():
            if not p['directory']:
                continue
            home=Path(p['directory']).resolve()
            if not home.is_dir():
                warnings.append(p['name']+' 的目录当前不可用')
                continue
            for current,dirs,files in os.walk(home):
                dirs[:]=[d for d in dirs if not d.startswith('.') and d.lower() not in
                         ('node_modules','__pycache__','site-packages','工作记录','工作记忆','项目记忆')
                         and not (Path(current)/d).is_symlink() and not getattr(os.path,'isjunction',lambda p:False)(Path(current)/d)]
                for name in files:
                    f=Path(current)/name
                    if f in paths or name.startswith(('.','~$')) or not DOC.search(name) or f.is_symlink():
                        continue
                    try:
                        day=datetime.fromtimestamp(f.stat().st_mtime).date().isoformat()
                    except OSError:
                        continue
                    paths.add(f)
                    rows.append(dict(title=name,kind='本地文件',day=day,path=f,url=f.as_uri(),identity=str(f)))
        by=defaultdict(list)
        doc_projects=defaultdict(set)
        evidence_map={}
        rows.sort(key=lambda r:r['kind']!='本地文件')
        pending=[]
        existing=set()
        for r in rows:
            typ=r['kind']
            if not r['title'] or not useful(r['title']):
                continue
            k=r['key']=key(typ+'|'+(norm(r['title']) if typ in ('打开文档','对话主题') else r['identity']))
            if k in existing:
                continue
            existing.add(k)
            path=r.get('path')
            matches=rule(r['title'],path,projects.values(),r.get('tag'))
            # The model's subject alone isn't evidence for a project. A verbatim
            # name found in two independent views must also support the match.
            if typ=='对话主题' and not rule('',None,projects.values(),r['tag']):
                matches={}
            directories={i:'指定目录' for i,p in projects.items() if path and p['directory'] and path.is_relative_to(Path(p['directory']).resolve())}
            docname=norm(r['title'])
            if typ in ('打开文档','收集文件') and len(family(r['title']))>=4:
                candidates=doc_projects.get(docname,set())
                if len(candidates)==1 and '' not in candidates:
                    matches.setdefault(next(iter(candidates)),'项目中有同名文件')
            if r.get('bound') and r['bound'] not in projects:
                continue
            if r.get('bound') in projects:
                matches={r['bound']:'绑定主页'}
            elif k in pins:
                matches={pins[k]:'手动指定'} if pins[k] in projects else {}
                if pins[k]=='-':
                    if typ=='本地文件':
                        doc_projects[docname].add('')
                    continue
            elif directories:
                matches=directories
            if typ=='本地文件' and len(matches)!=1:
                doc_projects[docname].add('')
            if len(matches)==1:
                pid,r['why']=next(iter(matches.items()))
                if typ=='本地文件':
                    doc_projects[docname].add(pid)
                if typ=='收集文件':
                    evidence_map[r['identity']]=(pid,r['day'])
                by[pid].append(r)
            elif matches or typ in ('工作记录','对话主题','收集文件','文档摘要'):
                if not matches and typ=='收集文件' and re.match(r'^(截图|图片|录音|视频)?[\s\d_-]+\.',r['title']):
                    continue
                r['why']=' / '.join(projects[i]['name'] for i in matches) if matches else '暂无明确方向'
                pending.append(r)
        for d in diffs:
            if len(d['ids'])==2 and all(e in evidence_map for e in d['ids']):
                db.execute('insert or replace into diffs values (?,?)',(key('|'.join(d['ids'])),json.dumps(d)))
        for k,data in db.execute('select id,data from diffs').fetchall():
            d=json.loads(data)
            if not all(e in evidence_map for e in d['ids']):
                db.execute('delete from diffs where id=?',(k,))
                continue
            first,last=(evidence_map[e] for e in d['ids'])
            if first[0]==last[0]:
                by[first[0]].append(dict(title=d['title'],day=last[1],kind=d['kind'],key=k,detail=clean(d['body'])[:450],
                                        why='本机两版核对',bound=None,derived=True))
        def card(r):
            note=r.get('note') or {}
            lines=[label+' · '+clean(note[k])[:350] for k,label in (
                ('Progress','工作进展'),('Decision','决定'),('Next','下一步'))
                if note.get(k) and not (k=='Next' and note.get('Closed'))]
            lines.extend(clean(section)+' · '+clean(quote) for section,quote in r.get('quotes',[]))
            return dict(excerpts=lines,title=r['title'],why=r['why'],kind=r['kind'],day=r['day'],key=r['key'],
                        url=r.get('url',''),fixed=bool(r.get('bound') or r.get('derived')),detail=r.get('detail',''))
        index=[]
        for i,p in projects.items():
            title=re.sub(r'[<>:"/\\|?*\x00-\x1f]','／',p['name'])[:68].rstrip(' .')
            file=folder/(i+' · '+title+'.md')
            items=group(by[i])
            review(db,p,by[i])
            p['highlights']=highlights(items)
            body=project_body(items)
            if any(r.get('derived') or (r['kind'] in ('对话主题','文档摘要') and r.get('detail')) for r in items) and p['highlights']:
                body='## 进展与思路\n\n'+'\n'.join('- '+md(s) for s in p['highlights'])+'\n\n'+body
            if p.get('focus') and p['focus']!=p['name']:
                body='**关注**　'+md(p['focus'])+'\n\n'+body
            if not publish(file,p['name'],body):
                warnings.append(file.name+' 自动区有改动，已保留原文并暂停覆盖')
            p.update(file=str(file),items=[card(r) for r in items],**digest(p,items))
            index.append('- ['+md(p['name'])+']('+file.as_uri()+')　'+str(len(items))+' 组')
        intro='## 关注方向\n\n'+'\n'.join(index)+'\n\n文件、会议和对话只作线索。尚未归属的内容仍可在原处查找。'
        if not publish(folder/'项目目录.md','项目记忆',intro):
            warnings.append('目录有手动改动，已保留原文')
        db.execute('insert or replace into refreshed values (1,?)',(datetime.now().isoformat(timespec='seconds'),))
        db.commit()
        return dict(projects=list(projects.values()),pending=[card(r) for r in sorted(pending,key=lambda r:r['day'],reverse=True)],selected=chosen,
                    seen=seen,warning='。'.join(warnings))
    finally:
        if c:
            c.close()
        db.close()

if __name__=='__main__':
    ap=argparse.ArgumentParser()
    ap.add_argument('--root',type=Path,required=True)
    ap.add_argument('--data',type=Path,default=Path(os.getenv('SHIJIN_DATA',HERE/'data'))/'journal.db')
    ap.add_argument('--edit',action='store_true')
    args=ap.parse_args()
    try:
        req=json.loads(sys.stdin.buffer.readline().decode('utf-8-sig')) if args.edit else {}
        reply=update(args.root,args.data,req.get('action'),req.get('diffs',[]))
    except ValueError as exc:
        reply={'error':str(exc)[:100]}
    print(json.dumps(reply,ensure_ascii=True))
