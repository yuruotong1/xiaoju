import sys, sqlite3, tempfile, json, time
from datetime import datetime,timedelta
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'src'))
import project_memory as pm

def test(root):
    source=root/'fixture.db'
    day=datetime.now().date().isoformat()
    p=root/day/'工作记录'
    p.mkdir(parents=True)
    (p/'sample.jpg').touch()
    other=root/'研发部'
    other.mkdir()
    path=other/'任务书.docx'
    path.touch()
    db=sqlite3.connect(source)
    db.executescript("""
    create table topics(id,name);
    insert into topics values (1,'青山计划'),(2,'青山计划二期'),(3,'北岸');
    create table items(origin,identity,title,day,body);
    create table bindings(origin,kind,key,topic);
    create table fs_files(origin,path,name,day);
    """)
    db.execute("insert into bindings values ('Notion','page',?,1)",('a'*32,))
    db.execute("insert into items values ('Notion',?,?,?,?)",('Notion/'+'a'*32,'青山计划二期',day,'<content>## 一期\n已完成一期评审，待下一轮确认。</content>'))
    db.commit()
    db.close()
    journal=p/'时间线.tsv'
    now=datetime.fromisoformat(day)
    journal.write_text(''.join(f"{(now+timedelta(seconds=i*5)).isoformat(' ',timespec='milliseconds')}\t查看文档\t青山计划方案.docx\t画面\tsample.jpg\tH\n" for i in range(10000)),encoding='utf-8-sig')
    mem=root/'工作记忆'
    mem.mkdir()
    (mem/'整理记录.json').write_text(json.dumps({'Notes':{'m':{'Name':'青山计划初稿','Progress':'完成了初稿','Next':'约评审'}}}))
    for title in ['青山计划二期.docx','中北岸试技术.pdf','普通文件.docx','青山计划草稿v1.docx','青山计划草稿v2.docx']:
        (root/day/title).touch()
    ticks=(now-datetime.min).days*864000000000
    ai=mem/'对话接续.json'
    ai.write_text(json.dumps(dict(Status='ready',Name='青山计划讨论',Ids=['a','b'],Time=ticks)))
    def run(**action):
        return pm.update(root,source,action)
    start=time.monotonic()
    r=run()
    tm=time.monotonic()
    a,b,c=r['projects']
    assert r['seen']==10000 and len(a['items'])==4 and not b['items'] and not c['items'],a['items']
    assert len(r['pending'])==4
    page=Path(a['file'])
    contents=page.read_text('utf-8-sig')
    assert '完成了初稿' in contents and '约评审' in contents and '一期评审' in contents and '另有 1 份' in contents
    assert '打开过的文档' not in contents and '青山计划方案.docx' not in contents
    saved=page.stat().st_mtime_ns
    r2=run()
    assert not r2['seen'] and saved==page.stat().st_mtime_ns
    print('10k -> 1 group, first %.3fs; unchanged %.3fs, zero new rows, no file rewrite'%(tm-start,time.monotonic()-tm))
    page.write_text(contents.replace('我的笔记','我的笔记\n手写意见'),encoding='utf-8-sig')
    conflict=next(x for x in r['pending'] if '二期' in x['title'])
    r=run(op='pin',item=conflict['key'],id='2')
    assert len(r['projects'][1]['items'])==1
    ai.write_text(json.dumps(dict(Status='ready',Name='工作会议安排',Ids=['a','b'],Project='青山计划',Time=ticks+10000)))
    r=run(op='save',name='蓝天工作组',terms='新蓝天，第三方质检',directory=str(other))
    assert '手写意见' in page.read_text('utf-8-sig') and '工作会议安排' in page.read_text('utf-8-sig')
    assert len(r['projects'][-1]['items'])==1 and r['projects'][-1]['items'][0]['why']=='指定目录'
    assert len(run()['projects'][1]['items'])==1
    with journal.open('a',encoding='utf-8') as f:
        f.write(day+' 21:22:23.000\t查看文档\t新蓝天计划.docx\t画面\tsample.jpg\tH')
    assert run()['seen']==0
    with journal.open('a',encoding='utf-8') as f:
        f.write('\n')
    r=run()
    assert r['seen']==1 and len(r['projects'][-1]['items'])==2
    passive=r['projects'][-1]
    assert passive['changes']==[] and not passive['brief'] and not passive['summary'] and not passive['latest']
    run(op='view',id=passive['id'],stamp=passive['stamp'])
    with journal.open('a',encoding='utf-8') as f:
        f.write(day+' 21:24:00.000\t查看文档\t新蓝天计划.docx\t画面\tsample.jpg\tH2\n')
        f.write(day+' 21:25:00.000\t浏览网页\t新蓝天广告.docx\t画面\tsample.jpg\tH3\n')
    assert run()['projects'][-1]['changes']==[]
    print('PASS: open-only history kept out of progress, same title and browser ignored')
    ids=[]
    with journal.open('a',encoding='utf-8') as f:
        for i in (1,2):
            ts=day+f' 22:00:0{i}.000'
            name='青山计划对比v'+str(i)+'.docx'
            (p/name).touch()
            f.write('\t'.join([ts,'收集',name,'文件',name,'H'])+'\n')
            ids.append(pm.evidence(ts,name,'H'))
    comparison=dict(title='青山计划对比',kind='正文对比',body='新增一段说明',ids=ids)
    pm.update(root,source,diffs=[comparison])
    assert '新增一段说明' in page.read_text('utf-8-sig')
    run()
    assert '新增一段说明' in page.read_text('utf-8-sig')
    run(op='pin',id='2',item=pm.key('收集文件|'+ids[0]))
    assert '新增一段说明' not in page.read_text('utf-8-sig')
    print('PASS: stored two-source comparison, removed on cross-project correction')
    r=run(op='focus',text='请帮我持续关注青山计划的第一轮评审')
    assert r['selected']=='1' and len(r['projects'])==4 and '第一轮评审' in page.read_text('utf-8-sig')
    assert len(run(op='pause',id='1')['projects'])==3 and page.exists()
    assert len(run(op='focus',text='青山计划')['projects'])==4
    print('PASS: single field focus, pause, restore without deleting notes')
    first=run()['projects'][0]
    run(op='view',id='1',stamp=first['stamp'])
    assert not run()['projects'][0]['changes']
    (root/day/'青山计划新资料.docx').touch()
    assert run()['projects'][0]['changes']==[]
    def progress(msg):
        (mem/'整理记录.json').write_text(json.dumps({'Notes':{'m':{'Name':'青山计划初稿','Progress':msg}}}))
    progress('初稿完成了第二轮评审')
    fresh=run()['projects'][0]
    assert len(fresh['changes'])==1 and '第二轮评审' in fresh['changes'][0]
    assert run()['projects'][0]['changes']==fresh['changes']
    progress('评审日期改为周三')
    assert len(run(op='view',id='1',stamp=fresh['stamp'])['projects'][0]['changes'])==1
    assert run(op='view',id='1',stamp=fresh['stamp'])['projects'][0]['changes']
    latest=run()['projects'][0]
    assert not run(op='view',id='1',stamp=latest['stamp'])['projects'][0]['changes']
    assert len(run(op='pause',id='1')['projects'])==3
    assert len(run(op='resume',id='1')['projects'])==4
    print('PASS: unread across hover, view, concurrent arrivals, stale token and undo')
    page.write_text('手写整页',encoding='utf-8-sig')
    assert run()['warning'] and page.read_text('utf-8-sig')=='手写整页'
    print('PASS: bindings, disambiguation, short names, manual choice, linked folder, document family, user notes, AI evidence, partial lines, protected edits')

with tempfile.TemporaryDirectory() as sandbox:
    test(Path(sandbox))
