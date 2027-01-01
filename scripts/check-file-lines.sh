#!/usr/bin/env bash
set -euo pipefail

MAX_LINES=600
failed=0

while IFS= read -r -d '' file; do
  case "$file" in
    *.g.cs|*.Designer.cs) continue ;;
  esac

  lines=$(wc -l < "$file" | tr -d ' ')
  if (( lines > MAX_LINES )); then
    printf 'ERROR: %s has %d lines (max %d)\n' "$file" "$lines" "$MAX_LINES" >&2
    failed=1
  fi
done < <(
  find . \
    \( -name .git -o -name bin -o -name obj -o -name node_modules -o -name dist -o -path '*/wwwroot/build' \) -prune \
    -o -type f \
    \( -name '*.cs' -o -name '*.razor' -o -name '*.ts' -o -name '*.tsx' -o -name '*.js' -o -name '*.jsx' -o -name '*.css' \) \
    -print0
)

if (( failed != 0 )); then
  exit 1
fi

printf 'OK: all source files are <= %d lines.\n' "$MAX_LINES"
