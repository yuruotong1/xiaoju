"""Index a user's exported message stream. Keep original text in its JSONL file."""
from contextlib import closing, ExitStack
from datetime import datetime,timedelta,timezone
import json
import os
from pathlib import Path
import sqlite3

TZ=timezone(timedelta(hours=8))


def accounts():
    home=Path.home()
    roots={home/"Documents",home/"WeChat Files"}
    for drive in "CDEFGHIJKLMNOPQRSTUVWXYZ":
        root=Path(drive+":/")
        if root.is_dir():
            roots.update([root,root/"wechat",root/"微信",root/"WeChat Files"])
    for name in ("xwechat","WeChat"):
        config=Path(os.getenv("APPDATA",""))/"Tencent"/name
        for pattern in ("config/*.ini","All Users/config/*.ini"):
            for f in config.glob(pattern):
                if f.stat().st_size<8192:
                    value=f.read_bytes().decode("utf-8-sig","ignore").strip("\x00\r\n ")
                    if len(value)<500 and "\x00" not in value and Path(value).is_absolute():
                        roots.add(Path(value))
    found=set()
    for root in roots:
        base=root if root.name=="xwechat_files" else root/"xwechat_files"
        for p in base.glob("*/db_storage"):
            if p.is_dir():
                found.add(str(p.parent.resolve()))
    return sorted(found)


def account_id(account):
    name=Path(account).name
    return name.rsplit("_",1)[0] if name.startswith("wxid_") and name.count("_")>=2 else name


def exports(account,extra=None):
    home=Path.home()
    roots=[Path(account),Path(account).parent.parent,home/"Downloads",home/"Desktop",home/"Documents"]
    candidates=set()
    for root in roots:
        for pattern in ("全部消息.jsonl","*/全部消息.jsonl","*/export/全部消息.jsonl","*/data/export/全部消息.jsonl"):
            candidates.update(root.glob(pattern))
    if extra:
        candidates.add(Path(extra))
    matched=[]
    for f in candidates:
        try:
            meta=json.loads((f.parent/"导出清单.json").read_text(encoding="utf-8-sig"))
            if f.is_file() and meta.get("account_id")==account_id(account):
                matched.append(f.resolve())
        except (OSError,ValueError):
            continue
    return sorted(matched,key=lambda p:p.stat().st_mtime_ns)


def connect(data):
    c=sqlite3.connect(data/"wechat-index.db",timeout=45)
    c.row_factory=sqlite3.Row
    c.executescript("""
    PRAGMA journal_mode=WAL;
    CREATE TABLE IF NOT EXISTS archives(id INTEGER PRIMARY KEY,path TEXT UNIQUE,size INTEGER,mtime INTEGER);
    CREATE TABLE IF NOT EXISTS inputs(account TEXT PRIMARY KEY,signature TEXT);
    CREATE TABLE IF NOT EXISTS messages(account TEXT,chat TEXT,day TEXT,msgkey TEXT,ts INTEGER,
        archive INTEGER,pos INTEGER,len INTEGER,name TEXT,PRIMARY KEY(account,chat,msgkey)) WITHOUT ROWID;
    CREATE INDEX IF NOT EXISTS chat_days ON messages(account,chat,day,ts);
    """)
    return c


def scan(c,path,account):
    stat=path.stat()
    with path.open("rb") as f:
        c.execute("INSERT OR IGNORE INTO archives(path) VALUES(?)",(str(path),))
        fid=c.execute("SELECT id FROM archives WHERE path=?",(str(path),)).fetchone()[0]
        c.execute("DELETE FROM messages WHERE archive=?",(fid,))
        pos=0
        for line in f:
            row=json.loads(line)
            if row.get("chat_category")=="订阅":
                pos+=len(line)
                continue
            ts=int(row["timestamp"])
            day=datetime.fromtimestamp(ts,TZ).date().isoformat()
            chat=row["chat_id"]
            server=str(row.get("server_id") or "0")
            key="s:"+server if server!="0" else "l:"+json.dumps([row["source_database"],row["source_table"],row["local_id"]])
            c.execute("INSERT OR REPLACE INTO messages VALUES(?,?,?,?,?,?,?,?,?)",
                (account,chat,day,key,ts,fid,pos,len(line),row.get("chat_name") or chat))
            pos+=len(line)
        if path.stat().st_mtime_ns!=stat.st_mtime_ns or pos!=stat.st_size:
            raise ValueError("导出文件仍在写入，请稍后同步")
        c.execute("UPDATE archives SET size=?,mtime=? WHERE id=?",(stat.st_size,stat.st_mtime_ns,fid))


def groups(data,account,files):
    with closing(connect(data)) as c:
        signature=json.dumps(["chats-only",[(str(f),f.stat().st_size,f.stat().st_mtime_ns) for f in files]])
        previous=c.execute("SELECT signature FROM inputs WHERE account=?",(account,)).fetchone()
        if not previous or signature!=previous[0]:
            with c:
                c.execute("DELETE FROM messages WHERE account=?",(account,))
                for path in files:
                    scan(c,path,account)
                c.execute("INSERT OR REPLACE INTO inputs VALUES(?,?)",(account,signature))
        yield from c.execute("""SELECT chat,day,max(name) name,count(*) n FROM messages
            WHERE account=? GROUP BY chat,day""",(account,))


def read_records(rows):
    with ExitStack() as stack:
        streams={}
        for r in rows:
            path=Path(r["path"])
            if path not in streams:
                st=path.stat()
                if (st.st_size,st.st_mtime_ns)!=(r["size"],r["mtime"]):
                    raise ValueError("导出文件有更新，请先同步微信")
                streams[path]=stack.enter_context(path.open("rb"))
            stream=streams[path]
            stream.seek(r["pos"])
            row=json.loads(stream.read(r["len"]))
            yield r,dict(key=r["msgkey"],time=datetime.fromtimestamp(r["ts"],TZ).strftime("%H:%M:%S"),
                sender=row.get("sender_name") or row.get("sender_id") or "",
                text=str(row.get("content") or row.get("display_text") or row.get("message_type") or ""))


def read_page(data,account,chat,day,offset):
    with closing(sqlite3.connect((data/"wechat-index.db").as_uri()+"?mode=ro",uri=True)) as c:
        c.row_factory=sqlite3.Row
        args=(account,chat,day)
        total=c.execute("SELECT count(*) FROM messages WHERE account=? AND chat=? AND day=?",args).fetchone()[0]
        records=c.execute("""SELECT m.*,a.path,a.size,a.mtime FROM messages m JOIN archives a ON a.id=m.archive
            WHERE account=? AND chat=? AND day=? ORDER BY ts,msgkey LIMIT 50 OFFSET ?""",args+(offset,))
        result=[msg for _,msg in read_records(records)]
        return dict(total=total,rows=result,offset=offset)
