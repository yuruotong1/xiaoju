# Xiaoju · 小橘

**See what changed. Ask why.**

I built Xiaoju because I could remember that a deadline moved, but often forgot why. It’s an early Windows desktop prototype that helps you retrace a project using notes, changes and other records you choose to keep.

[![Xiaoju — watch the 45-second product concept](media/Xiaoju-wide-cover.png)](https://github.com/yuruotong1/xiaoju/raw/refs/heads/master/media/Xiaoju-wide.mp4)

[Watch the 45-second demo](https://github.com/yuruotong1/xiaoju/raw/refs/heads/master/media/Xiaoju-wide.mp4) · [Vertical video](media/Xiaoju-portrait.mp4) · [English subtitles](media/Xiaoju.en.srt) · [中文使用说明](src/使用说明.md)

The video uses fictional data and an English concept interface. The current app is in Chinese. Chat shows the text excerpts it used. It cannot always reconstruct a decision or take you back to the exact screen shown in the film.

## Try it on Windows

Use 64-bit Windows 10 or 11 with Windows PowerShell, .NET Framework 4.8 and Python 3.10+ on your PATH. Clone this repository, then run these commands in PowerShell from the project folder.

```powershell
.\Start-Xiaoju.ps1
```

The script builds the app locally. For later launches, open `src\拾进文件柜.exe`. If you already have a copy running, quit it first. The desktop app uses Python's standard library for project indexing. Its optional reporting service has separate dependencies.

1. Hover over the orange and choose **＋ 新建**. Give a project a distinctive name.
2. Right-click and choose **开启持续记录** if you want screen recording. Check the clipboard option first. You can also drag in files or write in the **我的笔记** section of a project's Markdown file.
3. Click a project to ask a question. Click the orange to ask across projects. Set up Ollama or a compatible chat API in **••• → 大模型设置**.
4. Try asking “Why did the launch move?” and then “Who is following up?” Expand **查看参考记录** to check the evidence. Opening a file alone does not count as progress.

## What stays on your computer

- When enabled, recording checks the primary screen every five seconds. It retains selected snapshots, reuses similar images and can resume after restart. Click **REC** to stop. Screen and clipboard records can contain sensitive information. Pause before handling private material.
- The default cabinet is `%USERPROFILE%\Xiaoju`. Override it with `SHIJIN_CABINET` before launching. Settings are in `%LOCALAPPDATA%\Shijin`. Keep these folders outside the repository.
- A remote model receives questions, recent conversation and relevant text excerpts. Project chat does not send original screenshots or documents. Automatic processing has separate settings. Check the provider and scope before enabling it.
- Project conversations remain in memory while the chat window is open. Closing it clears the conversation. Saved project records remain on disk.

## Optional local reporting service

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r src\requirements.txt
.\.venv\Scripts\python.exe src\launch.py
```

The local dashboard uses port 8765. The template library and MCP endpoint use port 8766. Only connect trusted local clients. Connectors require your own accounts or exports. The WeChat importer reads compatible exported chat files. Credentials, databases and sample conversations are not bundled.

## 中文简介

小橘是我自己用的 Windows 工作记忆原型。给它一个关注方向，照常工作。过几天回来，悬停看项目进展，点击就能追问“为什么延期”“谁来跟进”，再展开摘录核对。

下载源码后，在项目根目录运行 `.\Start-Xiaoju.ps1`。先在「大模型设置」配置自己的模型。需要自动记录时，右键小橘开启持续记录。屏幕和剪贴板可能包含隐私信息，操作敏感内容前请先暂停。

## Tests

```powershell
python tests\test_project_memory.py
.\src\BuildCabinet.ps1 -OutputPath "$PWD\tests\ChatCheck.exe" -TestSource "$PWD\tests\ChatCheck.cs" -TestMain ChatCheck
.\tests\ChatCheck.exe
```

The default checks use synthetic examples and make no model requests. Running the chat test with `--live-model` instead also sends fictional test questions to the configured model.

## License

[MIT](LICENSE)
