"""A reversible, date-scoped view of source evidence."""
from collections import defaultdict
from contextlib import closing
from hashlib import sha256
from pathlib import Path, PureWindowsPath
import re
import sqlite3
from urllib.parse import quote

from material_index import EVENTS
from project_map import normalized
from wechat_channel import read_records


def fingerprint(identity, item):
    return sha256((identity or f"item:{item}").encode()).hexdigest()


def save_decisions(data, keys, topic):
    if not isinstance(keys,list) or not 1<=len(keys)<=10000 or any(
            not isinstance(k,str) or not re.fullmatch("[a-f0-9]{64}",k) for k in keys):
        raise ValueError("请选择要调整的材料")
    with closing(sqlite3.connect(data/"journal.db",timeout=10)) as c, c:
        c.execute("BEGIN IMMEDIATE")
        if topic is not None and not c.execute("SELECT 1 FROM topics WHERE id=?",(topic,)).fetchone():
            raise ValueError("项目已变更，请刷新")
        c.execute("CREATE TABLE IF NOT EXISTS work_choices (key TEXT PRIMARY KEY,topic INTEGER)")
        if topic is None:
            c.executemany("DELETE FROM work_choices WHERE key=?",[(k,) for k in keys])
        else:
            c.executemany("INSERT OR REPLACE INTO work_choices VALUES(?,?)",[(k,topic) for k in keys])


def noise(path):
    if path.name.startswith(("~$",".~","~WRL")) or path.suffix.lower() in {".tmp",".log",".bak",".swp",".part",".crdownload"}:
        return "临时文件或日志"
    if path.name.lower() in {"thumbs.db",".ds_store","desktop.ini"} or any(
        p.lower() in {"cache",".cache","__pycache__","debug_logs","temp_signatures","node_modules",".git"} for p in path.parts):
        return "缓存或工具生成文件"
    return ""


VERSION=re.compile(r"(?:[ _.-]*(?:[（(]\d+[）)]|副本|拷贝|修订版|终稿|定稿|最终版|[vV]\d+(?:\.\d+)*|20\d{6}))+$")
def document_name(stem):
    title=VERSION.sub("",stem).strip()
    return title if len(title)>=3 else stem


def file_digest(path,roots):
    try:
        current=Path(path).resolve(strict=True)
        if not any(current.is_relative_to(root) for root in roots):
            return None
        if not current.is_file() or not 0<current.stat().st_size<=64*1024*1024:
            return None
        digest=sha256()
        with current.open("rb") as stream:
            for block in iter(lambda:stream.read(1024*1024),b""):
                digest.update(block)
        return digest.hexdigest()
    except OSError:
        return None


def chat_content(data,refs,begin,end,accounts):
    path=data/"wechat-index.db"
    if not refs or not path.exists() or not accounts:
        return
    with closing(sqlite3.connect(path.as_uri()+"?mode=ro",uri=True)) as db:
        db.row_factory=sqlite3.Row
        rows=db.execute("""SELECT m.*,a.path,a.size,a.mtime,
            row_number() OVER(PARTITION BY account,chat,day ORDER BY ts,msgkey)-1 AS message_offset FROM messages m
            JOIN archives a ON a.id=m.archive WHERE day BETWEEN ? AND ? ORDER BY archive,pos""",(begin,end))
        for row,msg in read_records(r for r in rows if r["account"] in accounts):
            ref="wxday/"+row["account"]+"/"+quote(row["chat"],safe="")+"/"+row["day"]
            if ref in refs:
                yield ref,msg,row["message_offset"]


def organize(c,data,begin,end,accounts,query="",origins=()):
    projects={r["id"]:r["name"] for r in c.execute("SELECT id,name FROM topics")}
    choices={}
    if c.execute("SELECT 1 FROM sqlite_master WHERE name='work_choices'").fetchone():
        choices=dict(c.execute("SELECT key,topic FROM work_choices JOIN topics ON topics.id=work_choices.topic"))
    sql=EVENTS+"""SELECT m.id,m.title,m.day,m.origin,m.indexed_path,m.kind,
        coalesce(i.identity,f.identity) AS ident,i.blob,i.confirmed,i.topic
        FROM merged m LEFT JOIN items i ON i.id=m.id LEFT JOIN fs_files f ON f.id=-m.id
        ORDER BY m.day DESC,m.id"""
    rows=[r for r in c.execute(sql,(begin,end)*3) if not origins or r["origin"] in origins]
    revisions=defaultdict(list)
    for event in c.execute("SELECT item,seen,kind,detail FROM revisions WHERE seen BETWEEN ? AND ? ORDER BY id DESC",(begin,end)):
        revisions[event["item"]].append(dict(day=event["seen"],kind=event["kind"],detail=event["detail"]))
    needle=normalized(query)
    records=[]
    hidden=[]
    chat_refs={}
    warnings=[]
    roots=[Path(r[0]).resolve() for r in c.execute("SELECT loc FROM sources WHERE kind IN ('本地目录','百度网盘','PLAUD')") if Path(r[0]).is_dir()]
    copy_families=set()
    for row in rows:
        path=PureWindowsPath(row["title"])
        if re.search(r"副本|拷贝|[（(]\d+[）)]$",path.stem):
            copy_families.add((normalized(document_name(path.stem)),path.suffix.lower()))
    hashes={}
    rows.sort(key=lambda r:bool(re.search(r"副本|拷贝|[（(]\d+[）)]$",PureWindowsPath(r["title"]).stem)))
    for row in rows:
        ident=row["ident"] or ""
        location=row["indexed_path"] or ident.partition("/")[2]
        path=PureWindowsPath(location)
        local=path.is_absolute()
        key=fingerprint(ident,row["id"])
        item=dict(id=row["id"],key=key,day=row["day"],title=row["title"],origin=row["origin"],
                  path=str(path) if local else "",kind=row["kind"])
        if row["id"] in revisions:
            item["changes"]=revisions[row["id"]]
        title=row["title"]
        if local:
            reason=noise(path)
            if reason:
                hidden.append(dict(item,reason=reason))
                continue
            title=document_name(path.stem)
            digest=row["blob"]
            if not digest and (normalized(title),path.suffix.lower()) in copy_families:
                digest=file_digest(path,roots)
            if digest and digest!="e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855":
                duplicate=(digest,str(path.parent).casefold(),choices.get(key),row["topic"] if row["confirmed"] else None)
                if duplicate in hashes:
                    hidden.append(dict(item,reason="内容相同 · "+hashes[duplicate]))
                    continue
                hashes[duplicate]=row["title"]
        chat=ident.startswith("wxday/")
        if chat:
            title=title.rsplit(" · ",1)[0]
            item["chat_ref"]=ident[6:]
        fixed=choices.get(key,row["topic"] if row["confirmed"] else None)
        if fixed==0:
            hidden.append(dict(item,reason="已标为参考资料"))
            continue
        family=(str(path.parent).casefold(),normalized(title),path.suffix.lower()) if local else ("",key)
        match=not needle or needle in normalized(row["title"]+" "+item["path"])
        if needle and not match and not chat and row["id"]>0:
            body=c.execute("SELECT body FROM items WHERE id=?",(row["id"],)).fetchone()[0]
            match=needle in normalized(body or "")
        entry=dict(item=item,title=title,family=family,match=match,manual=fixed)
        records.append(entry)
        if needle and chat:
            chat_refs[ident]=entry
    try:
        for ref,message,offset in chat_content(data,chat_refs,begin,end,accounts):
            entry=chat_refs[ref]
            content=message["text"]
            if needle not in normalized(content):
                continue
            entry["match"]=True
            excerpts=entry["item"].setdefault("excerpts",[])
            if len(excerpts)<3:
                pos=max(0,content.casefold().find(needle)-38)
                excerpts.append(dict(sender=message["sender"],time=message["time"],offset=offset,
                                     text=("…" if pos else "")+content[pos:pos+150]+("…" if len(content)>pos+150 else "")))
    except (ValueError,OSError,sqlite3.Error):
        warnings.append("微信导出已变化或无法读取，部分会话仅按标题检索")
    records.sort(key=lambda r:r["item"]["day"],reverse=True)
    families=defaultdict(list)
    for record in records:
        families[record["family"]].append(record)
    result=[]
    for versions in families.values():
        if not any(v["match"] for v in versions):
            continue
        latest=versions[0]
        manual={projects[v["manual"]] for v in versions if v["manual"] in projects}
        result.append(dict(title=latest["title"],day=latest["item"]["day"],
                           manual_projects=sorted(manual),documents=[[v["item"] for v in versions]]))
    return dict(total=len(rows),groups=result,warnings=warnings,
                hidden=[h for h in hidden if not needle or needle in normalized(h["title"]+" "+h["path"])])
