#!/usr/bin/env bash
set -euo pipefail

app_dir=$(cd -- "$(dirname -- "$0")" && pwd -P)
if [[ ! -x "$app_dir/TaskManager" || ! -f "$app_dir/TaskManager-256.png" ]]; then
    echo "Run this script from the extracted TaskManager Linux package." >&2
    exit 2
fi

if [[ "$app_dir" == *$'\n'* || "$app_dir" == *$'\r'* ]]; then
    echo "The TaskManager directory cannot contain line breaks." >&2
    exit 2
fi

data_dir=${XDG_DATA_HOME:-"$HOME/.local/share"}
[[ "$data_dir" == /* ]] || data_dir="$HOME/.local/share"
app_id=com.github.tdav.taskmanager
icon_dir="$data_dir/icons/hicolor/256x256/apps"
desktop_dir="$data_dir/applications"
mkdir -p "$icon_dir" "$desktop_dir"
install -m 644 "$app_dir/TaskManager-256.png" "$icon_dir/$app_id.png"

# Escape both desktop-entry string parsing and Exec argument parsing.
executable=$(printf '%s' "$app_dir/TaskManager" | sed -e 's/\\/\\\\\\\\/g' -e 's/["$`]/\\\\&/g' -e 's/%/%%/g')
desktop_file="$desktop_dir/$app_id.desktop"
temporary_file=$(mktemp "$desktop_file.XXXXXX")
trap 'rm -f -- "$temporary_file"' EXIT
cat > "$temporary_file" <<ENTRY
[Desktop Entry]
Type=Application
Name=TaskManager
Comment=Monitor processes and system resources
Comment[ru]=Диспетчер задач и системных ресурсов
Exec="$executable"
Icon=$app_id
Terminal=false
Categories=System;Monitor;
StartupWMClass=$app_id
ENTRY
chmod 644 "$temporary_file"
mv -f -- "$temporary_file" "$desktop_file"
printf 'TaskManager launcher installed: %s\n' "$desktop_file"
