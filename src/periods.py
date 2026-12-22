from collections import Counter
from datetime import date, timedelta
import re
from os.path import commonprefix


def boundaries(period, end):
    finish=date.fromisoformat(end)
    begin={"日报":finish,"周报":finish-timedelta(days=finish.weekday()),"月报":finish.replace(day=1)}[period]
    return begin.isoformat(),finish.isoformat()


def evidence(origin,body):
    if origin=="Notion":
        body=re.sub(r'<date\b[^>]*\bstart="(\d{4}-\d{2}-\d{2})"[^>]*/>',r'\1',body)
        content=re.search(r"<content>(.*?)</content>",body,re.S)
        if content:
            return content[1].strip()
        if "<ancestor-path>" in body:
            props=re.search(r"<properties>(.*?)</properties>",body,re.S)
            return props[1].strip() if props else ""
    return body.strip()


def excerpt(text,limit=240):
    clean=" ".join(text.split())
    return clean[:limit]+("…" if len(clean)>limit else "")


def record(c,item,old,title,body,origin,blob):
    body=evidence(origin,body)
    if old is None:
        kind,detail="新增",excerpt(body) or "已收录原件"
    else:
        previous=evidence(origin,old["body"])
        if (title,body,blob)==(old["title"],previous,old["blob"]):
            return
        kind="更新"
        # Preserve multiplicity while comparing lines; do not send whole files to a model.
        lines=[s.strip() for s in body.splitlines() if s.strip()]
        old_lines=[s.strip() for s in previous.splitlines() if s.strip()]
        added=Counter(lines)-Counter(old_lines)
        removed=Counter(old_lines)-Counter(lines)
        detail=[]
        if len(added)==len(removed)==1:
            new,old_line=next(iter(added)),next(iter(removed))
            prefix=len(commonprefix((new,old_line)))
            new,old_line=new[prefix:],old_line[prefix:]
            suffix=len(commonprefix((new[::-1],old_line[::-1])))
            if suffix:
                new,old_line=new[:-suffix],old_line[:-suffix]
            if new or old_line:
                added=[new] if new else []
                removed=[old_line] if old_line else []
        if title!=old["title"]:
            detail.append("标题由「"+old["title"]+"」改为「"+title+"」")
        if added:
            detail.append("新增或改写 "+excerpt(" / ".join(list(added)[:3])))
        if removed:
            detail.append("移除或替换 "+excerpt(" / ".join(list(removed)[:3])))
        detail="；".join(detail) or ("段落顺序或格式有调整" if body!=previous else "原件内容已更新，提取的正文相同")
    c.execute("INSERT INTO revisions(item,seen,kind,title,detail) VALUES(?,?,?,?,?)",
              (item,date.today().isoformat(),kind,title,detail))


DATED=re.compile(r"(?<!\d)(20\d{2})[-/.年](\d{1,2})[-/.月](\d{1,2})日?(?!\d)")
ACTION=re.compile(r"完成|提交|交付|发布|上线|审核|评审|测试|验证|修复|编写|召开|讨论|推进|确认|计划|待办")


def dated_lines(record,begin,end):
    lines=[]
    if record["title"].lower().endswith((".json",".csv",".xlsx")):
        return lines
    for line in evidence(record["origin"],record["body"]).splitlines():
        if len(line)>1200 or not ACTION.search(line):
            continue
        for match in DATED.finditer(line):
            if match.start()>30:
                continue
            try:
                stamp=date(*map(int,match.groups())).isoformat()
            except ValueError:
                continue
            if begin<=stamp<=end:
                lines.append(dict(record,day=stamp,body=excerpt(line,500)))
                break
    return lines
