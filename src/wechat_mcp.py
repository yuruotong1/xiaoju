"""Local MCP tools for connected, exported WeChat conversations."""
from contextlib import closing, contextmanager
from datetime import date,timedelta
from urllib.request import Request as LocalRequest, ProxyHandler, build_opener
from urllib.error import HTTPError
import json
import os
from pathlib import Path
import sqlite3
import sys
from urllib.parse import quote, unquote

from mcp.server.fastmcp import FastMCP
from starlette.requests import Request
from starlette.responses import HTMLResponse, JSONResponse, Response
from starlette.concurrency import run_in_threadpool
from pydantic import validate_call
from material_index import query_updates
import wechat_channel as wx
import work_items
import report_templates

DATA=Path(os.environ.get("SHIJIN_DATA",Path(__file__).resolve().parent/"data")).resolve()
server=FastMCP("拾进资料服务",host="127.0.0.1",port=8766,stateless_http=True,json_response=True,
    instructions="生成汇报前必须先用 prepare_report 传入统计起止日、模板和可选来源，再用 report_page 等待同步完成并分页读取模板及资料。需要确认模板默认周期时可先读 get_template。起草前应用 writing_preferences 中的偏好，当前用户要求和模板优先。按本次要求临时分类，保留出处，说明失败来源与覆盖缺口。")


def writing_preferences():
    """Only fixed guidance goes to callers. Never export notes, votes or corrections."""
    rules={
        "brief":"删去铺垫和重复说明，先给结论，保留关键事实。",
        "plain":"直接写正文，去掉 Markdown 标记和装饰。",
        "list":"多个事项分行列出，每行只写一件事。",
        "uncertain":"严格区分进展和结果。未经证实的完成状态改为待核实。",
        "neutral":"去掉宣传性评价，只写具体动作和可核对的数据。",
        "no_intro":"省略问候和“以下是”等开场语，直接进入正文。",
    }
    result=["日常浏览、复制、模型回答和示例不能作为个人成果。不要把截断的句子写进汇报。"]
    path=Path(os.environ.get("SHIJIN_CABINET",Path.home() / "Xiaoju"))/"工作记忆"/"纠正偏好.json"
    try:
        state=json.loads(path.read_text(encoding="utf-8-sig"))
        for key,text in rules.items():
            examples=state["Votes"].get(key,[])
            if key not in state["Blocked"] and isinstance(examples,list) and len(set(examples))>=2:
                result.append(text)
    except (OSError,ValueError,KeyError,TypeError,AttributeError):
        pass
    return result


@contextmanager
def database(name):
    path=DATA/name
    if not path.is_file():
        raise ValueError("请先在拾进连接微信并完成聊天记录同步")
    with closing(sqlite3.connect(path.as_uri()+"?mode=ro",uri=True,timeout=10)) as conn:
        conn.row_factory=sqlite3.Row
        conn.execute("BEGIN")
        yield conn


def accounts():
    with database("journal.db") as conn:
        return sorted({wx.account_id(r[0]) for r in conn.execute("SELECT loc FROM sources WHERE kind='微信'") if Path(r[0]).is_dir()})


def date_range(start,end):
    begin,last=date.fromisoformat(start),date.fromisoformat(end)
    if not 0<=(last-begin).days<31:
        raise ValueError("每次查询可选 1 至 31 天")
    return begin.isoformat(),last.isoformat()


def scope(ids):
    return "account IN ("+",".join("?" for _ in ids)+")" if ids else "0"


def reference(row):
    return "/".join(quote(row[k],safe="") for k in ("account","chat","day"))


@server.tool()
def chat_coverage() -> dict:
    """查看已连接微信账号的聊天记录起止日期和消息数。"""
    ids=accounts()
    if not ids:
        return {"accounts":[]}
    with database("wechat-index.db") as c:
        rows=c.execute("SELECT account,min(day) AS first_day,max(day) AS last_day,count(*) AS messages FROM messages WHERE "+scope(ids)+" GROUP BY account",ids)
        return {"accounts":[dict(r) for r in rows]}


@server.tool()
def list_chat_days(start:str,end:str,conversation:str="",offset:int=0) -> dict:
    """按发送日期列出会话，可用会话名片段筛选。每次最多 31 天，每页 50 个会话日。"""
    begin,last=date_range(start,end)
    ids=accounts()
    with database("wechat-index.db") as c:
        rows=c.execute("""SELECT account,chat,day,max(name) AS name,count(*) AS messages
            FROM messages WHERE """+scope(ids)+""" AND day BETWEEN ? AND ? GROUP BY account,chat,day
            HAVING instr(max(name),?)>0 ORDER BY day DESC,messages DESC,account,chat LIMIT 51 OFFSET ?""",
            (*ids,begin,last,conversation,max(0,offset)))
        page=list(rows)
    return {"rows":[dict(conversation=r["name"],day=r["day"],messages=r["messages"],ref=reference(r)) for r in page[:50]],
            "next_offset":max(0,offset)+50 if len(page)>50 else None}


@server.tool()
def search_messages(keyword:str,start:str,end:str,offset:int=0) -> dict:
    """在指定日期的聊天正文中做字面搜索。每页 20 条，使用返回的 ref 和 message_offset 读取上下文。"""
    begin,last=date_range(start,end)
    if not keyword.strip():
        raise ValueError("请输入关键词")
    ids=accounts()
    matches=[]
    offset=max(0,offset)
    with database("wechat-index.db") as c:
        rows=c.execute("""WITH dated AS (
            SELECT m.*,row_number() OVER(PARTITION BY account,chat,day ORDER BY ts,msgkey)-1 AS message_offset
            FROM messages m WHERE """+scope(ids)+""" AND day BETWEEN ? AND ?)
            SELECT d.*,a.path,a.size,a.mtime FROM dated d JOIN archives a ON a.id=d.archive
            ORDER BY day DESC,ts DESC,account,chat,msgkey LIMIT -1 OFFSET ?""",(*ids,begin,last,offset))
        for position,(row,msg) in enumerate(wx.read_records(rows),offset+1):
            index=msg["text"].find(keyword)
            if index<0:
                continue
            matches.append(dict(ref=reference(row),conversation=row["name"],day=row["day"],time=msg["time"],
                sender=msg["sender"],key=msg["key"],excerpt=msg["text"][max(0,index-120):index+len(keyword)+160],
                message_offset=row["message_offset"]))
            if len(matches)==20:
                return {"rows":matches,"next_offset":position}
    return {"rows":matches,"next_offset":None}


@server.tool()
def read_chat(ref:str,offset:int=0,limit:int=12) -> dict:
    """根据检索返回的 ref 分页读取当天的原文。offset 从 0 开始，limit 为 1 至 50。"""
    parts=ref.split("/")
    if len(parts)!=3 or not 1<=limit<=50 or offset<0:
        raise ValueError("请使用查询返回的 ref 和有效的分页参数")
    account,chat,stamp=map(unquote,parts)
    if account not in accounts():
        raise ValueError("此账号尚未连接")
    date.fromisoformat(stamp)
    page=wx.read_page(DATA,account,chat,stamp,offset)
    return {"ref":ref,"day":stamp,"total":page["total"],"rows":page["rows"][:limit],
            "next_offset":offset+limit if offset+limit<page["total"] else None}


@server.tool()
def list_sources() -> dict:
    """查看来源、最近一次同步状态以及已收录的材料类型。"""
    with database("journal.db") as c:
        return {"sources":[dict(r) for r in c.execute("SELECT kind,status FROM sources ORDER BY id")],
                "materials":[dict(r) for r in c.execute("SELECT origin,count(*) AS records FROM items GROUP BY origin")]}


@server.tool()
def list_updates(start:str,end:str,origin:str="",offset:int=0) -> dict:
    """列出各来源指定日期内的变化，返回材料 id，可按来源过滤。含起止日，每页 50 条。"""
    begin,last=date_range(start,end)
    with database("journal.db") as c:
        return query_updates(c,begin,last,origin,max(0,offset))


@server.tool()
def read_material(id:int,offset:int=0) -> dict:
    """用更新清单中的 id 读取已收录正文，每页 8000 字。微信会话返回 read_chat 引用。"""
    offset=max(0,offset)
    with database("journal.db") as c:
        if id<0:
            row=c.execute("SELECT name AS title,path,origin,day FROM fs_files WHERE id=? AND origin!='微信附件'",(-id,)).fetchone()
            if row:
                return dict(row,status="仅收录文件位置")
        else:
            row=c.execute("""SELECT title,origin,day,identity,substr(body,?,8000) AS text,length(body) AS length,status
                FROM items WHERE id=?""",(offset+1,id)).fetchone()
            if row:
                result=dict(row)
                identity=result.pop("identity") or ""
                if identity.startswith("wxday/"):
                    result["chat_ref"]=identity.removeprefix("wxday/")
                    result["status"]="用 read_chat 读取会话原文"
                result["next_offset"]=offset+8000 if offset+8000<result["length"] else None
                return result
    raise ValueError("没有找到这份材料")


def work_view(start,end,query=""):
    begin,last=date_range(start,end)
    ids=accounts()
    with database("journal.db") as c:
        return work_items.organize(c,DATA,begin,last,ids,query)


@server.tool()
def list_work(start:str,end:str,query:str="",project:str="",offset:int=0) -> dict:
    """按日期检索未分类的材料，支持标题、目录、已收录正文及微信消息，每页 20 条。project 仅用于查询历史人工标注。"""
    result=work_view(start,end,query)
    groups=[g for g in result["groups"] if not project or project in g["manual_projects"]]
    offset=max(0,offset)
    page=[]
    for g in groups[offset:offset+20]:
        page.append(dict(title=g["title"],day=g["day"],origin=g["documents"][0][0]["origin"],
                         documents=[[r["id"] for r in versions] for versions in g["documents"]]))
    return dict(total=len(groups),hidden=len(result["hidden"]),items=page,warnings=result["warnings"],
                next_offset=offset+20 if offset+20<len(groups) else None)


@server.tool()
def get_template(template_id:int=0,name:str="") -> dict:
    """读取模板。body 为文字要求。文字样式见 layout，Word 或 Excel 须下载 file_url 或调用 read_template_file，在原件副本上填入资料。"""
    rows=report_templates.library(DATA)["templates"]
    options=[dict(id=t["id"],name=t["name"],preferred=bool(t["preferred"])) for t in rows]
    if template_id or name:
        selected=next((t for t in rows if (not template_id or t["id"]==template_id) and (not name or t["name"]==name)),None)
        if not selected:
            raise ValueError("未找到指定模板，请先调用 get_template 查看可选清单")
    else:
        selected=next((t for t in rows if t["preferred"]),None)
    return dict(template=selected,available=options,writing_preferences=writing_preferences())


@server.tool()
def read_template_file(template_id:int,revision:int,offset:int=0) -> dict:
    """按 get_template 返回的 id 和 revision 取原件。逐块解码 base64 并按顺序拼接，直到 next_offset 为空。"""
    from base64 import b64encode
    _,filename,raw=report_templates.template_file(DATA,template_id,revision)
    if not 0<=offset<len(raw):
        raise ValueError("文件偏移量无效")
    chunk=raw[offset:offset+24576]
    end=offset+len(chunk)
    return dict(filename=filename,size=len(raw),base64=b64encode(chunk).decode("ascii"),
                next_offset=end if end<len(raw) else None)


def collector(path,payload=None):
    port=int(os.getenv("SHIJIN_PORT","8765"))
    req=LocalRequest(f"http://127.0.0.1:{port}/api/"+path,
        data=json.dumps(payload).encode() if payload is not None else None,
        headers={"Content-Type":"application/json","X-Shijin":"1"})
    try:
        with build_opener(ProxyHandler({})).open(req,timeout=15) as response:
            return json.load(response)
    except HTTPError as error:
        raise ValueError(json.load(error).get("error","同步请求失败")) from error
    except OSError as error:
        raise ValueError("无法连接本机同步服务，请重新打开资料服务") from error


@server.tool()
def prepare_report(start:str,end:str,template_id:int=0,origins:list[str]|None=None) -> dict:
    """汇报第一步。传入含首尾的 YYYY-MM-DD 起止日，按来源刷新。origins 省略时用全部，可传如 ["微信","PLAUD"]。返回 job_id，随后用 report_page 查询进度和资料。"""
    first,last=date.fromisoformat(start),date.fromisoformat(end)
    if first>last:
        raise ValueError("开始日期不能晚于结束日期")
    template=get_template(template_id)["template"]
    if not template:
        raise ValueError("请指定 template_id")
    job=collector("prepare-report",dict(start=first.isoformat(),end=last.isoformat(),
                    template_id=template["id"],origins=origins or []))
    return dict(**job,next_tool="report_page",retry_after_seconds=5,writing_preferences=writing_preferences())


@server.tool()
def report_page(job_id:str,offset:int=0,window:int=0) -> dict:
    """同一 job_id 复用一次同步。queued/running 时等候重查。ready/partial 返回模板和范围内材料，按 next 参数翻页。partial 必须说明失败来源和缓存限制。"""
    if len(job_id)!=32 or not job_id.isalnum() or offset<0 or window<0:
        raise ValueError("任务编号或分页参数无效")
    job=collector("report-job/"+job_id)
    if job["state"] in ("queued","running"):
        return dict(**job,retry_after_seconds=10)
    if job["state"]=="failed":
        return dict(**job,error="同步失败，请检查数据源后重试")
    first=date.fromisoformat(job["start"])
    last=date.fromisoformat(job["end"])
    if window*31>(last-first).days:
        raise ValueError("分页超出本次日期范围")
    end=last-timedelta(days=window*31)
    start=end-timedelta(days=min(30,(end-first).days))
    origins=job["origins"]
    include_chat=not origins or "微信" in origins
    ids=accounts() if include_chat else []
    with database("journal.db") as conn:
        result=work_items.organize(conn,DATA,start.isoformat(),end.isoformat(),ids,origins=origins)
    groups=result["groups"]
    items=[]
    for group in groups[offset:offset+30]:
        versions=group["documents"][0]
        items.append(dict(title=group["title"],day=group["day"],origin=versions[0]["origin"],
                          id=versions[0]["id"],other_versions=[r["id"] for r in versions[1:]]))
    following=None
    if offset+30<len(groups):
        following=dict(job_id=job_id,window=window,offset=offset+30)
    elif start>first:
        following=dict(job_id=job_id,window=window+1,offset=0)
    page=dict(**job,window_start=start.isoformat(),window_end=end.isoformat(),items=items,
              next=following,warnings=result["warnings"])
    if not offset and not window:
        page["writing_preferences"]=writing_preferences()
        page["template"]=get_template(job["template_id"])["template"]
        if include_chat:
            coverage=chat_coverage() if (DATA/"wechat-index.db").exists() else {"accounts":[]}
            page["chat_coverage"]=coverage
            if not coverage["accounts"] or any(r["last_day"]<job["end"] or r["first_day"]>job["start"] for r in coverage["accounts"]):
                page["warnings"].append("微信聊天导出未覆盖完整统计周期")
    return page


READERS={fn.__name__:validate_call(fn) for fn in (list_sources,list_updates,read_material,chat_coverage,list_chat_days,search_messages,read_chat,list_work,get_template,read_template_file,report_page)}


def local_request(request):
    hosts={"127.0.0.1:8766","localhost:8766"}
    origin=request.headers.get("origin")
    return request.headers.get("host") in hosts and (origin is None or origin in {"http://"+h for h in hosts})


@server.custom_route("/",methods=["GET"])
async def home(request:Request):
    if not local_request(request):
        return HTMLResponse("Forbidden",403)
    return HTMLResponse(Path(__file__).with_name("templates").joinpath("service.html").read_text(encoding="utf8"))


@server.custom_route("/api",methods=["GET"])
async def guide(request:Request):
    if not local_request(request):
        return JSONResponse({},403)
    tools=await server.list_tools()
    return JSONResponse({"service":"shijin-materials","mcp":"/mcp","usage":"prepare_report 使用 POST /api/prepare_report，参数为 JSON。其他工具使用 GET /api/工具名，参数放在查询字符串中",
        "tools":[{"name":t.name,"description":t.description,"parameters":t.inputSchema} for t in tools]})


@server.custom_route("/work",methods=["GET"])
async def work_page(request:Request):
    if not local_request(request):
        return HTMLResponse("Forbidden",403)
    return HTMLResponse(Path(__file__).with_name("templates").joinpath("work.html").read_text(encoding="utf8"))


@server.custom_route("/templates/{tid:int}/{rev:int}/file",methods=["GET"])
async def download_template(request:Request):
    if not local_request(request):
        return Response(status_code=403)
    try:
        kind,name,raw=await run_in_threadpool(report_templates.template_file,DATA,request.path_params["tid"],request.path_params["rev"])
    except ValueError as e:
        return JSONResponse({"error":str(e)},404)
    return Response(raw,media_type=report_templates.MIME[kind],headers={"Cache-Control":"no-store",
        "Content-Disposition":"attachment; filename*=UTF-8''"+quote(name,safe="")})


@server.custom_route("/templates",methods=["GET","POST"])
async def templates(request:Request):
    if not local_request(request):
        return JSONResponse({},403)
    try:
        change=None
        if request.method=="POST":
            if request.headers.get("X-Shijin")!="1":
                return JSONResponse({},403)
            if request.headers.get("content-type","").startswith("multipart/form-data"):
                if int(request.headers.get("content-length",0))>report_templates.MAX_FILE+512*1024:
                    raise ValueError("模板文件上限为 25 MB")
                async with request.form(max_files=1,max_fields=2) as form:
                    change=json.loads(form["metadata"])
                    change.pop("original",None)
                    if "file" in form:
                        upload=form["file"]
                        change["filename"]=Path(upload.filename).name
                        change["original"]=await upload.read(report_templates.MAX_FILE+1)
            else:
                change=await request.json()
                change.pop("original",None)
        result=await run_in_threadpool(report_templates.library,DATA,change)
        return JSONResponse(result,headers={"Cache-Control":"no-store"})
    except sqlite3.IntegrityError:
        return JSONResponse({"error":"名称已存在，请换个名字"},409)
    except (KeyError,ValueError,AttributeError,TypeError,sqlite3.Error) as e:
        return JSONResponse({"error":str(e)},400)


@server.custom_route("/work/data",methods=["GET","POST"])
async def work_data(request:Request):
    if not local_request(request):
        return JSONResponse({},403)
    try:
        if request.method=="POST":
            if request.headers.get("X-Shijin")!="1":
                return JSONResponse({},403)
            body=await request.json()
            await run_in_threadpool(work_items.save_decisions,DATA,body["keys"],body["topic"])
            return JSONResponse({"saved":True})
        params=request.query_params
        view=await run_in_threadpool(work_view,params["start"],params["end"],params.get("query",""))
        return JSONResponse(view,headers={"Cache-Control":"no-store"})
    except (KeyError,ValueError,TypeError,sqlite3.Error) as error:
        return JSONResponse({"error":str(error)},400)


@server.custom_route("/api/prepare_report",methods=["POST"])
async def prepare_http(request:Request):
    if not local_request(request) or request.headers.get("content-type","").split(";")[0]!="application/json":
        return JSONResponse({},403)
    try:
        result=await run_in_threadpool(validate_call(prepare_report),**await request.json())
        return JSONResponse(result,headers={"Cache-Control":"no-store"})
    except (TypeError,ValueError,sqlite3.Error) as error:
        return JSONResponse({"error":str(error)},400)


@server.custom_route("/api/{name}",methods=["GET"])
async def read_http(request:Request):
    if not local_request(request):
        return JSONResponse({},403)
    fn=READERS.get(request.path_params["name"])
    if not fn:
        return JSONResponse({"error":"未知工具"},404)
    try:
        result=await run_in_threadpool(fn,**dict(request.query_params))
        return JSONResponse(result,headers={"Cache-Control":"no-store"})
    except (ValueError,OSError,sqlite3.Error) as e:
        return JSONResponse({"error":str(e)},400)


if __name__=="__main__":
    if sys.argv[1:]==["--config"]:
        print(json.dumps({"mcpServers":{"shijin-wechat":{"command":sys.executable,
            "args":[str(Path(__file__).resolve())]}}},ensure_ascii=False,indent=2))
    elif sys.argv[1:]==["--serve"]:
        server.run(transport="streamable-http")
    else:
        server.run(transport="stdio")
