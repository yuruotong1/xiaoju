"""Browser OAuth and Streamable HTTP for the two hosted MCP services."""
import base64
import hashlib
import json
import re
import uuid
import secrets
import threading
import time
from datetime import date, datetime, timedelta
from urllib.parse import urlencode

import requests


HOSTS = {"Notion": "https://mcp.notion.com", "PLAUD": "https://mcp.plaud.ai"}
LOCK = threading.RLock()
PENDING = {}


def checked(response, operation):
    if not response.ok:
        raise ValueError(f"{operation}失败（HTTP {response.status_code}）。请检查网络、权限或重新连接。")
    return response.json()


def metadata(kind):
    host = HOSTS[kind]
    info = checked(requests.get(host + "/.well-known/oauth-authorization-server", timeout=15), "读取授权信息")
    if info["issuer"].rstrip("/") != host or "S256" not in info["code_challenge_methods_supported"]:
        raise ValueError("授权服务信息不匹配")
    for key in ("authorization_endpoint", "token_endpoint", "registration_endpoint"):
        if not info[key].startswith(host + "/"):
            raise ValueError("授权端点与服务不匹配")
    return info


def start(kind, callback, read, save):
    info = metadata(kind)
    cache_key = "oauth.client." + kind + "." + callback
    client = read(cache_key)
    if not client:
        client = checked(requests.post(info["registration_endpoint"], json={
            "client_name": "Shijin Reports", "redirect_uris": [callback],
            "grant_types": ["authorization_code", "refresh_token"], "response_types": ["code"],
            "token_endpoint_auth_method": "none"}, timeout=20), "注册客户端")["client_id"]
        save(cache_key, client)
    verifier = secrets.token_urlsafe(48)
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
    state, browser = secrets.token_urlsafe(32), secrets.token_urlsafe(32)
    with LOCK:
        for key in list(PENDING):
            if PENDING[key]["expires"] < time.time():
                del PENDING[key]
        PENDING[state] = dict(kind=kind, callback=callback, client=client, verifier=verifier,
                              browser=browser, expires=time.time()+600, endpoint=info["token_endpoint"])
    params = dict(client_id=client, redirect_uri=callback, state=state, response_type="code",
                  resource=HOSTS[kind]+"/mcp", code_challenge=challenge, code_challenge_method="S256")
    return info["authorization_endpoint"]+"?"+urlencode(params), browser


def store_tokens(kind, response, client, endpoint, save, previous=None):
    data = checked(response, "交换授权")
    token = dict(access=data["access_token"], refresh=data.get("refresh_token") or previous,
                 expiry=time.time()+int(data.get("expires_in") or 3600), client=client, endpoint=endpoint)
    save("oauth.token."+kind, json.dumps(token))
    return token


def finish(args, browser, save):
    with LOCK:
        flow = PENDING.get(args.get("state"))
        if not flow or flow["expires"] < time.time() or not secrets.compare_digest(flow["browser"], browser or ""):
            raise ValueError("授权已过期，请返回数据源重新连接")
        del PENDING[args["state"]]
        kind = flow["kind"]
        if args.get("error") or not args.get("code"):
            raise ValueError("授权未完成")
        if args.get("iss") and args["iss"].rstrip("/") != HOSTS[kind]:
            raise ValueError("授权来源不匹配")
        response = requests.post(flow["endpoint"], data=dict(grant_type="authorization_code",code=args["code"],
            redirect_uri=flow["callback"], client_id=flow["client"],code_verifier=flow["verifier"],
            resource=HOSTS[kind]+"/mcp"), timeout=25)
        store_tokens(kind,response,flow["client"],flow["endpoint"],save)
        return kind


def access(kind, read, save, rejected=None):
    with LOCK:
        token = json.loads(read("oauth.token."+kind) or "{}")
        if token.get("access") and token["expiry"] > time.time()+60 and rejected != token["access"]:
            return token["access"]
        if not token.get("refresh"):
            raise ValueError(kind+" 需要重新授权")
        response = requests.post(token["endpoint"], data=dict(grant_type="refresh_token",client_id=token["client"],
            refresh_token=token["refresh"],resource=HOSTS[kind]+"/mcp"), timeout=25)
        return store_tokens(kind,response,token["client"],token["endpoint"],save,token["refresh"])["access"]


class MCP:
    def __init__(self, kind, read, save):
        self.kind, self.read, self.save = kind, read, save
        self.url = HOSTS[kind]+"/mcp"
        self.headers = {"Accept":"application/json, text/event-stream"}
        self.seq = 0
        result = self.rpc("initialize", {"protocolVersion":"2025-06-18","capabilities":{},
                                         "clientInfo":{"name":"Shijin","version":"2.0"}})
        self.headers["MCP-Protocol-Version"] = result["protocolVersion"]
        self.rpc("notifications/initialized", {}, notify=True)
        self.tools = {}
        for page in self.pages("tools/list", {}):
            self.tools.update({t["name"]:t for t in page["tools"]})

    def rpc(self, method, params, notify=False):
        if self.kind!="PLAUD":
            return self._rpc(method,params,notify)
        operation={"initialize":"建立连接","notifications/initialized":"确认连接","tools/list":"获取工具列表",
                   "list_files":"获取录音列表","get_transcript":"读取转写"}.get(params.get("name",method))
        if not operation:
            return self._rpc(method,params,notify)
        for attempt in range(3):
            try:
                return self._rpc(method,params,notify)
            except requests.RequestException as error:
                if isinstance(error,requests.exceptions.SSLError):
                    raise ValueError(f"PLAUD {operation}时 TLS 连接失败") from error
                reason="连接中断"
                if isinstance(error,requests.exceptions.ProxyError):
                    reason="代理连接失败"
                elif isinstance(error,requests.Timeout):
                    reason="请求超时"
                elif isinstance(error,requests.exceptions.JSONDecodeError):
                    reason="返回数据格式异常"
                if attempt==2:
                    raise ValueError(f"PLAUD {operation}时{reason}，已尝试 3 次") from error
                time.sleep(2**attempt)

    def _rpc(self, method, params, notify=False):
        self.seq += 1
        payload = dict(jsonrpc="2.0",method=method,params=params)
        if not notify:
            payload["id"] = self.seq
        try:
            token = access(self.kind,self.read,self.save)
        except requests.RequestException as error:
            raise ValueError(f"{self.kind} 刷新授权时网络请求失败") from error
        for attempt in range(2):
            headers = dict(self.headers,Authorization="Bearer "+token)
            with requests.post(self.url,json=payload,headers=headers,stream=True,timeout=(15,90)) as r:
                if r.status_code == 401 and attempt == 0:
                    token = access(self.kind,self.read,self.save,token)
                    continue
                if not r.ok:
                    if self.kind=="PLAUD" and r.status_code>=500:
                        raise ValueError(f"PLAUD 服务暂时不可用（HTTP {r.status_code}）")
                    if r.status_code==429:
                        raise ValueError(f"{self.kind} 请求过于频繁，请稍后重试")
                    raise ValueError(f"{self.kind} 拒绝访问（HTTP {r.status_code}），请检查授权")
                if r.headers.get("Mcp-Session-Id"):
                    self.headers["Mcp-Session-Id"] = r.headers["Mcp-Session-Id"]
                if notify:
                    return
                if "event-stream" in r.headers.get("Content-Type",""):
                    parts = []
                    for line in r.iter_lines():
                        if line.startswith(b"data:"):
                            parts.append(line[5:].strip())
                        if not line and parts:
                            message = json.loads(b"\n".join(parts))
                            parts.clear()
                            if message.get("id")==self.seq:
                                break
                    else:
                        raise ValueError("MCP 服务未返回结果")
                else:
                    message = r.json()
                if "error" in message or "result" not in message:
                    raise ValueError(f"{self.kind} 无法完成 {method}")
                return message["result"]

    def pages(self, method, params):
        seen = set()
        while True:
            page = self.rpc(method,params)
            yield page
            cursor = page.get("nextCursor")
            if not cursor:
                return
            if cursor in seen:
                raise ValueError("MCP 返回了重复分页")
            seen.add(cursor)
            params = dict(params,cursor=cursor)

    def call(self, names, args):
        name = next((n for n in names if n in self.tools), None)
        if not name:
            raise ValueError("当前授权未提供所需工具 "+names[0])
        result = self.rpc("tools/call",dict(name=name,arguments=args))
        if result.get("isError"):
            raise ValueError(f"{self.kind} 的 {name} 调用失败，请检查账号权限或重新连接")
        if result.get("structuredContent"):
            return result["structuredContent"]
        content = "\n".join(x["text"] for x in result.get("content",[]) if x["type"]=="text")
        try:
            return json.loads(content)
        except ValueError:
            return content


def source_date(value):
    if isinstance(value,(int,float)) or str(value).isdigit():
        value = float(value)
        return datetime.fromtimestamp(value/1000 if value>1e11 else value).date().isoformat()
    if value:
        return date.fromisoformat(str(value)[:10]).isoformat()
    return date.today().isoformat()


def notion_items(mcp, projects, watched=()):
    # Follow real child-page blocks, never arbitrary links in the document.
    tree={}
    def remember_children(ident,body):
        content=re.search(r"<content>(.*?)</content>",body,re.S)
        descendants=[]
        if content:
            for url,title in re.findall(r'<page\b[^>]*\burl="([^"]+)"[^>]*>([^<]*)</page>',content[1]):
                child=re.search(r"([a-fA-F0-9]{32})(?:[/?#]|$)",url.replace("-",""))
                if child:
                    descendants.append((child[1].lower(),title))
        tree[ident.replace("-","").lower()]=descendants
    name = next((n for n in ("notion-search","notion-ai-search") if n in mcp.tools),None)
    if not name:
        raise ValueError("此账号未开放 Notion 搜索")
    props = mcp.tools[name]["inputSchema"].get("properties",{})
    queries = [dict(query=t["name"]) for t in projects]
    if "sort" in props:
        queries.append(dict(query="",sort="last_edited"))
    seen = set()
    if not queries and not watched:
        queries.append(dict(query=""))
    for args in queries:
        try:
            result = mcp.call([name],args)
        except ValueError:
            if args.get("sort") and len(queries)>1:
                continue
            raise
        while True:
            if not isinstance(result,dict) or not isinstance(result.get("results"),list):
                raise ValueError("无法解析 Notion 搜索结果")
            for page in result["results"]:
                if page.get("type","page")!="page" or not page.get("id") or page["id"] in seen:
                    continue
                seen.add(page["id"])
                data = mcp.call(["notion-fetch"],{"id":page["id"]})
                body = data.get("text","") if isinstance(data,dict) else str(data)
                remember_children(page["id"],body)
                if body.strip():
                    stamp=page.get("last_edited_time") or page.get("timestamp")
                    yield page["id"],page.get("title") or "Notion 页面",body,source_date(stamp) if stamp else None
            cursor=result.get("next_cursor")
            if not cursor or "cursor" not in props:
                break
            args=dict(args,cursor=cursor)
            result=mcp.call([name],args)
    queue=[(b["key"],b["label"]) for b in watched]
    walked=set()
    while queue:
        key,title=queue.pop()
        if key in walked:
            continue
        walked.add(key)
        if key not in tree:
            ident=str(uuid.UUID(key))
            data=mcp.call(["notion-fetch"],{"id":ident})
            body=data.get("text","") if isinstance(data,dict) else str(data)
            remember_children(key,body)
            if body.strip():
                stamp=data.get("last_edited_time") if isinstance(data,dict) else None
                yield ident,(data.get("title") if isinstance(data,dict) else None) or title or "Notion 页面",body,source_date(stamp) if stamp else None
        queue.extend(tree[key])


def plaud_items(mcp,progress=None,period=None):
    since = period[0] if period else (date.today()-timedelta(days=30)).isoformat()
    seen=set()
    for page in range(1,1001):
        filters=dict(page=page,page_size=50,date_from=since)
        if period and "date_to" in mcp.tools["list_files"]["inputSchema"]["properties"]:
            filters["date_to"]=period[1]
        result=mcp.call(["list_files"],filters)
        listing=result if isinstance(result,list) else next((result[k] for k in ("files","recordings","data","file_list","data_file_list") if isinstance(result.get(k),list)),None)
        if listing is None:
            raise ValueError("无法解析 PLAUD 录音列表")
        for f in listing:
            ident=f.get("id") or f.get("file_id")
            if not ident or ident in seen:
                continue
            seen.add(ident)
            value=f.get("created_at") or f.get("start_time") or f.get("start_at")
            stamp=source_date(value) if value else None
            if stamp and (stamp < since or (period and stamp>period[1])):
                continue
            if progress:
                progress(f"正在读取录音转写 · 第 {len(seen)} 条")
            args={"file_id":ident}
            if "limit" in mcp.tools["get_transcript"]["inputSchema"]["properties"]:
                args["limit"]=500
            lines=[]
            cursors=set()
            while True:
                data=mcp.call(["get_transcript"],args)
                if isinstance(data,str):
                    lines.append(data)
                    break
                entries=next((data[k] for k in ("utterances","transcript","transcripts","transaction","items","segments","text","data") if k in data),[])
                if isinstance(entries,str):
                    lines.append(entries)
                elif isinstance(entries,list):
                    lines.extend(e if isinstance(e,str) else (e.get("text") or e.get("content") or "") for e in entries)
                cursor=data.get("next_cursor")
                if not cursor:
                    break
                if cursor in cursors:
                    raise ValueError("PLAUD 转写分页异常")
                cursors.add(cursor)
                args=dict(args,cursor=cursor)
            body="\n".join(lines).strip()
            if body:
                yield str(ident),f.get("name") or f.get("filename") or "PLAUD 录音",body,stamp
        if len(listing)<50:
            break
