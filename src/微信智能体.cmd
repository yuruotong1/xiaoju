@echo off
cd /d "%~dp0.."
call codex -c "mcp_servers.shijin-wechat.command='%~dp0..\.venv\Scripts\python.exe'" -c "mcp_servers.shijin-wechat.args=['%~dp0wechat_mcp.py']" %*
