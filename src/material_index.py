from pathlib import Path


EVENTS="""WITH events AS (
        SELECT item,day,kind,1 AS priority,0 AS seq,'' AS detail FROM file_dates WHERE day BETWEEN ? AND ?
        UNION ALL SELECT item,seen,'同步发现'||kind,0,id,detail FROM revisions WHERE seen BETWEEN ? AND ?
        UNION ALL SELECT coalesce(i.id,-f.id),v.day,'文件修改',2,0,'' FROM fs_changes v JOIN fs_files f ON f.id=v.file
            LEFT JOIN items i ON i.identity=f.identity WHERE v.day BETWEEN ? AND ? AND f.origin!='微信附件'
    ), ranked AS (
        SELECT *,row_number() OVER(PARTITION BY item ORDER BY day DESC,priority DESC,seq DESC) AS position FROM events
    ), merged AS (SELECT r.item AS id,coalesce(i.title,f.name) AS title,coalesce(i.origin,f.origin) AS origin,
            i.identity,coalesce(f.path,'') AS indexed_path,coalesce(i.blob!='',0) AS downloadable,
            r.day,r.kind,r.detail FROM ranked r LEFT JOIN items i ON i.id=r.item
            LEFT JOIN fs_files f ON f.id=-r.item WHERE position=1) """


def query_updates(c,begin,end,origin,offset):
    dates=(begin,end)*3
    counts=dict(c.execute(EVENTS+"SELECT origin,count(*) FROM merged GROUP BY origin",dates).fetchall())
    total=counts.get(origin,0) if origin else sum(counts.values())
    result=c.execute(EVENTS+"SELECT * FROM merged WHERE (?='' OR origin=?) ORDER BY day DESC,title,id LIMIT 50 OFFSET ?",dates+(origin,origin,offset))
    entries=[]
    for record in result:
        entry=dict(record)
        identity=entry.pop("identity") or ""
        path=identity.partition("/")[2]
        entry["path"]=entry.pop("indexed_path") or (path if Path(path).is_absolute() else "")
        entries.append(entry)
    return dict(total=total,origins=sorted(counts),items=entries,offset=offset)
