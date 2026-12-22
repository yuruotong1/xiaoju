"""Reusable reporting instructions stored separately from collected material."""
from contextlib import closing
from io import BytesIO
import sqlite3
from zipfile import ZipFile, BadZipFile
from xml.etree import ElementTree

STARTERS=[
    ("工作记录","按用户指定周期和本次关注的问题整理，未指定时间时先确认。逐项写明日期、工作内容、进展或结果、后续安排及来源。区分讨论、计划与已完成的工作，缺少依据的内容留空。"),
    ("日报","默认范围为今天。按今日进展、待协调事项、明日安排输出。每项写清动作和结果，计划仅使用原文已明确的安排。"),
    ("周报","默认范围为本周一至今天。先概括本周关键成果，再按工作方向列出进展、交付物和当前状态，最后列待协调事项与下周安排。同一事项多次讨论只写一次，以最新可核实结论为准。"),
    ("月报","默认范围为本月一日至今天。分重点成果、各方向进展、风险与下月计划。优先写可验证的业务数据、阶段性成果及交付物，明确统计口径。")
]


LAYOUTS={
    "工作记录":"【日期】｜【工作内容】\n进展或结果：\n后续安排：\n来源：",
    "日报":"工作日报｜【日期】\n\n一、今日进展\n1. 【事项】—【结果】\n\n二、待协调事项\n\n三、明日安排",
    "周报":"工作周报｜【起止日期】\n\n一、本周关键成果\n\n二、各方向进展\n【方向】\n· 本周进展：\n· 交付物：\n· 当前状态：\n\n三、待协调事项\n\n四、下周安排",
    "月报":"【年月】工作月报\n\n一、重点成果\n\n二、各方向进展\n【方向】\n【业务数据及统计口径】\n【阶段性成果及交付物】\n\n三、风险与下月计划"
}
MIME={"docx":"application/vnd.openxmlformats-officedocument.wordprocessingml.document",
      "xlsx":"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"}
MAX_FILE=25*1024*1024


def check_file(kind,filename,raw):
    if not filename.lower().endswith("."+kind) or len(raw)>MAX_FILE:
        raise ValueError(f"请选择 25 MB 以内的 .{kind} 文件")
    main="word/document.xml" if kind=="docx" else "xl/workbook.xml"
    try:
        with ZipFile(BytesIO(raw)) as z:
            if z.getinfo(main).file_size>64*1024*1024 or z.getinfo("[Content_Types].xml").file_size>1024*1024:
                raise ValueError("模板内容过大")
            manifest=ElementTree.fromstring(z.read("[Content_Types].xml"))
            if not any(e.get("PartName")=="/"+main and e.get("ContentType")==MIME[kind]+".main+xml" for e in manifest):
                raise ValueError("文件内容与所选格式不一致")
            with z.open(main) as xml:
                root=next(ElementTree.iterparse(xml,events=("start",)))[1]
                if root.tag.split("}")[-1]!=("document" if kind=="docx" else "workbook"):
                    raise ValueError("模板正文格式错误")
    except (KeyError,BadZipFile,ElementTree.ParseError,RuntimeError,StopIteration) as error:
        raise ValueError("无法读取模板，请检查文件格式或加密设置") from error


def template_file(data,template_id,revision):
    with closing(sqlite3.connect(data/"report-templates.db")) as c:
        row=c.execute("SELECT kind,filename,original FROM templates WHERE id=? AND revision=? AND original IS NOT NULL",
                      (template_id,revision)).fetchone()
    if not row:
        raise ValueError("原件已变更，请重新读取模板")
    return row


def library(data,change=None):
    with closing(sqlite3.connect(data/"report-templates.db",timeout=8)) as c,c:
        c.row_factory=sqlite3.Row
        c.execute("BEGIN IMMEDIATE")
        c.execute("""CREATE TABLE IF NOT EXISTS templates(
            id INTEGER PRIMARY KEY, name TEXT UNIQUE, body TEXT, revision INTEGER DEFAULT 1,
            preferred INTEGER DEFAULT 0)""")
        if not c.execute("SELECT 1 FROM templates").fetchone():
            c.executemany("INSERT INTO templates(name,body) VALUES(?,?)",STARTERS)
            c.execute("UPDATE templates SET preferred=1 WHERE id=1")
        if "kind" not in {r["name"] for r in c.execute("PRAGMA table_info(templates)")}:
            c.execute("ALTER TABLE templates ADD COLUMN kind TEXT DEFAULT 'text'")
            c.execute("ALTER TABLE templates ADD COLUMN layout TEXT DEFAULT ''")
            c.execute("ALTER TABLE templates ADD COLUMN filename TEXT DEFAULT ''")
            c.execute("ALTER TABLE templates ADD COLUMN original BLOB")
            for name,body in STARTERS:
                c.execute("UPDATE templates SET layout=? WHERE name=? AND body=?",(LAYOUTS[name],name,body))
        selected=None
        if change is not None:
            name=change["name"].strip()
            body=change["body"].strip()
            if not name or not body or len(name)>80 or len(body)>30000:
                raise ValueError("请填写模板名称和文字要求，名称最多 80 字，要求最多 30000 字")
            selected=change.get("id")
            source=selected or change.get("source")
            old=c.execute("SELECT * FROM templates WHERE id=?",(source,)).fetchone() if source else None
            if source and (not old or change.get("revision")!=old["revision"]):
                raise ValueError("模板已被修改，请刷新后再编辑")
            kind=change.get("kind",old["kind"] if old else "text")
            layout=filename=""
            raw=None
            if kind=="text":
                layout=change.get("layout",old["layout"] if old else "")
                if len(layout)>30000 or ("kind" in change and not layout.strip()):
                    raise ValueError("请填写文字样式，最多 30000 字")
            elif kind in MIME:
                raw=change.get("original")
                if raw is not None:
                    filename=change["filename"]
                    check_file(kind,filename,raw)
                elif old and old["kind"]==kind:
                    filename,raw=old["filename"],old["original"]
                else:
                    raise ValueError("请上传相应的模板原件")
            else:
                raise ValueError("请选择文字、Word 或 Excel")
            values=(name,body,kind,layout,filename,raw)
            if selected is None:
                selected=c.execute("INSERT INTO templates(name,body,kind,layout,filename,original) VALUES(?,?,?,?,?,?)",values).lastrowid
            else:
                c.execute("""UPDATE templates SET name=?,body=?,kind=?,layout=?,filename=?,original=?,
                    revision=revision+1 WHERE id=?""",(*values,selected))
            if change.get("preferred"):
                c.execute("UPDATE templates SET preferred=0 WHERE preferred=1")
            c.execute("UPDATE templates SET preferred=? WHERE id=?",(int(bool(change.get("preferred"))),selected))
        items=[]
        for row in c.execute("SELECT id,name,body,revision,preferred,kind,layout,filename,length(original) AS size FROM templates ORDER BY id"):
            item=dict(row)
            if item["size"]:
                item["file_url"]=f"http://127.0.0.1:8766/templates/{row['id']}/{row['revision']}/file"
            items.append(item)
        return dict(selected=selected,templates=items)
