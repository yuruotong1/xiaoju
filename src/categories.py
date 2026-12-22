SHEET, SLIDE, DOC, CODE, MEET, CHAT, FILES, READ, WEB, OTHER = (
    "查看或编辑表格","查看或制作演示","查看或编辑文档","查看或修改代码","会议窗口",
    "沟通与协作","查找或整理文件","阅读材料","浏览网页","窗口活动")
LABELS={SHEET,SLIDE,DOC,CODE,MEET,CHAT,FILES,READ,WEB,OTHER}
APP_GROUPS={
 "使用 AI 助手":"com.openai.codex com.openai.chat com.openai.chatgpt com.anthropic.claudefordesktop",
 SHEET:"com.apple.iwork.numbers com.microsoft.excel",
 SLIDE:"com.apple.iwork.keynote com.microsoft.powerpoint",
 DOC:"com.apple.iwork.pages com.microsoft.word com.apple.notes com.apple.textedit notion.id md.obsidian",
 CODE:"com.microsoft.vscode com.apple.dt.xcode com.todesktop.230313mzl4w4u92 com.apple.terminal com.googlecode.iterm2",
 MEET:"us.zoom.xos",
 CHAT:"com.tencent.xinwechat com.tencent.wework com.apple.ichat com.tinyspeck.slackmacgap com.microsoft.teams2 com.microsoft.outlook com.apple.mail com.bytedance.feishu",
 FILES:"com.apple.finder",
 READ:"com.apple.preview com.adobe.reader",
 WEB:"com.apple.safari com.google.chrome org.mozilla.firefox com.microsoft.edgemac company.thebrowser.browser com.brave.browser"
}
APPS={app:label for label,apps in APP_GROUPS.items() for app in apps.split()}
