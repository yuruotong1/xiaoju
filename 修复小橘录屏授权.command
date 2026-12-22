#!/bin/zsh
# Clear one resource for one signed application only, never at startup.
set -eu
cd "${0:A:h}"
app="${1:-$PWD/小橘.app}"
if [[ ! -d "$app" ]]; then app="$PWD/dist/小橘.app"; fi
if [[ ! -d "$app" || "$(/usr/bin/defaults read "$app/Contents/Info.plist" CFBundleIdentifier 2>/dev/null)" != local.xiaoju.recorder ]]; then
    echo "找不到小橘。请把这个工具放在小橘.app 所在的目录。"
    exit 1
fi
/usr/bin/codesign --verify --deep --strict "$app"
if /usr/bin/pgrep -x 小橘 >/dev/null; then
    echo '请先从小橘菜单选择「退出小橘」，再重新打开本工具。'
    exit 1
fi
echo '仅当小橘更新后已授权仍无法录制时使用。仅清除当前用户对小橘的录屏授权。'
echo '完成后将重新打开小橘，需由你在 macOS 中允许录屏。不会删除记录。'
read -r "reply?输入 YES 并按回车继续，其他输入取消："
[[ "$reply" == YES ]] || exit 0
/usr/bin/tccutil reset ScreenCapture local.xiaoju.recorder
/usr/bin/open "$app"
