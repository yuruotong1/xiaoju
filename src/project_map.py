"""Resolve project ownership from explicit boundaries and visible titles."""
import re
import unicodedata
from pathlib import PureWindowsPath


def normalized(value):
    return " ".join(unicodedata.normalize("NFKC",value).casefold().split())


def source_keys(origin,identity,title,body=""):
    keys=[]
    if identity and re.match(r"^\d+/[A-Za-z]:[\\/]|^\d+/\\\\",identity) and origin!="微信":
        path=PureWindowsPath(identity.split("/",1)[1])
        keys.extend(("folder",str(p).casefold(),str(p)) for p in path.parents if p!=p.parent)
    elif origin=="Notion" and identity and identity.startswith("Notion/"):
        keys.append(("page",identity[7:].replace("-","").lower(),title))
        ancestry=re.search(r"<ancestor-path>(.*?)</ancestor-path>",body,re.S)
        if ancestry:
            for tag in re.findall(r"<(?:parent-page|ancestor-\d+-page)\b[^>]*>",ancestry[1]):
                link=re.search(r'\burl="([^"]+)"',tag)
                label=re.search(r'\btitle="([^"]+)"',tag)
                if link:
                    ident=re.search(r"([a-fA-F0-9]{32})(?:[/?#]|$)",link[1].replace("-",""))
                    if ident:
                        keys.append(("page",ident[1].lower(),label[1] if label else "上级页面"))
    elif origin in ("PLAUD","ChatGPT / AI") and title.strip() and title not in ("AI 对话","PLAUD 录音"):
        keys.append(("series",normalized(title),title))
    return keys


class ProjectMap:
    def __init__(self,topics,bindings):
        self.rules={(r["origin"],r["kind"],r["key"]):r["topic"] for r in bindings}
        self.aliases={}
        for t in topics:
            names=[t["name"],*re.split(r"[,，、;；\n]",t["keywords"])]
            for name in names:
                key=normalized(name)
                if key:
                    self.aliases.setdefault(key,set()).add(t["id"])
        self.names=sorted(self.aliases,key=len,reverse=True)

    def resolve(self,origin,identity,title,body=""):
        keys=source_keys(origin,identity,title,body)
        for kind,key,_ in keys:
            project=self.rules.get((origin,kind,key))
            if project is not None:
                return project
        title=normalized(title)
        choices=set()
        # Consume longer names first. A separately mentioned second project
        # still contributes a conflicting candidate.
        for name in self.names:
            if name not in title:
                continue
            if len(name)<3 or name.isascii():
                tokens=re.findall(r"\w+",re.sub("[与和及]"," ",title))
                if name not in tokens:
                    continue
            choices.update(self.aliases[name])
            title=title.replace(name," ")
        for kind,_,label in keys:
            candidate=PureWindowsPath(label).name if kind=="folder" else label
            choices.update(self.aliases.get(normalized(candidate),set()))
        return next(iter(choices)) if len(choices)==1 else None
