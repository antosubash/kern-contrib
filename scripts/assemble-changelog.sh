#!/usr/bin/env bash
set -euo pipefail

version=""
since_ref=""
to_ref=""
seen_version=false
seen_since=false
seen_to=false

usage() {
  printf 'Usage: %s [--dry-run] [--version <ver>] [--since <ref|none>] [--to <ref>]\n' "$0" >&2
}

while (( $# > 0 )); do
  case "$1" in
    --dry-run)
      shift
      ;;
    --version)
      if [[ "$seen_version" == true ]]; then
        printf 'ERROR: Duplicate --version option.\n' >&2
        exit 2
      fi
      if (( $# < 2 )) || [[ -z "$2" ]] || [[ "$2" == --* ]]; then
        printf 'ERROR: --version requires a non-empty value.\n' >&2
        exit 2
      fi
      version="$2"
      seen_version=true
      shift 2
      ;;
    --version=*)
      if [[ "$seen_version" == true ]]; then
        printf 'ERROR: Duplicate --version option.\n' >&2
        exit 2
      fi
      version="${1#--version=}"
      if [[ -z "$version" ]]; then
        printf 'ERROR: --version requires a non-empty value.\n' >&2
        exit 2
      fi
      seen_version=true
      shift
      ;;
    --since)
      if [[ "$seen_since" == true ]]; then
        printf 'ERROR: Duplicate --since option.\n' >&2
        exit 2
      fi
      if (( $# < 2 )) || [[ -z "$2" ]] || [[ "$2" == --* ]]; then
        printf 'ERROR: --since requires a non-empty value.\n' >&2
        exit 2
      fi
      since_ref="$2"
      seen_since=true
      shift 2
      ;;
    --since=*)
      if [[ "$seen_since" == true ]]; then
        printf 'ERROR: Duplicate --since option.\n' >&2
        exit 2
      fi
      since_ref="${1#--since=}"
      if [[ -z "$since_ref" ]]; then
        printf 'ERROR: --since requires a non-empty value.\n' >&2
        exit 2
      fi
      seen_since=true
      shift
      ;;
    --to)
      if [[ "$seen_to" == true ]]; then
        printf 'ERROR: Duplicate --to option.\n' >&2
        exit 2
      fi
      if (( $# < 2 )) || [[ -z "$2" ]] || [[ "$2" == --* ]]; then
        printf 'ERROR: --to requires a non-empty value.\n' >&2
        exit 2
      fi
      to_ref="$2"
      seen_to=true
      shift 2
      ;;
    --to=*)
      if [[ "$seen_to" == true ]]; then
        printf 'ERROR: Duplicate --to option.\n' >&2
        exit 2
      fi
      to_ref="${1#--to=}"
      if [[ -z "$to_ref" ]]; then
        printf 'ERROR: --to requires a non-empty value.\n' >&2
        exit 2
      fi
      seen_to=true
      shift
      ;;
    *)
      printf 'ERROR: Unknown argument: %s\n' "$1" >&2
      usage
      exit 2
      ;;
  esac
done

if [[ -z "$version" ]]; then
  if [[ -f "Directory.Build.props" ]]; then
    version="$(sed -n 's/.*<VersionPrefix>\([^<]*\)<\/VersionPrefix>.*/\1/p' Directory.Build.props | head -n 1 | tr -d '[:space:]')"
  fi
  if [[ -z "$version" ]]; then
    version="unreleased"
  fi
fi

in_git_repo=false
if git rev-parse --is-inside-work-tree > /dev/null 2>&1; then
  in_git_repo=true
fi

if [[ -n "$to_ref" ]]; then
  if [[ "$in_git_repo" != true ]]; then
    printf 'ERROR: --to requires a git repository.\n' >&2
    exit 1
  fi
  if ! to_commit="$(git rev-parse --verify "${to_ref}^{commit}" 2>/dev/null)"; then
    printf 'ERROR: Invalid --to ref: %s\n' "$to_ref" >&2
    exit 1
  fi
elif [[ "$in_git_repo" == true ]]; then
  to_commit="$(git rev-parse --verify "HEAD^{commit}" 2>/dev/null || true)"
else
  to_commit=""
fi

if [[ "$seen_since" == true ]] && [[ "$since_ref" != "none" ]]; then
  if [[ "$in_git_repo" != true ]]; then
    printf 'ERROR: --since requires a git repository.\n' >&2
    exit 1
  fi
  if ! git rev-parse --verify "${since_ref}^{commit}" > /dev/null 2>&1; then
    printf 'ERROR: Invalid --since ref: %s\n' "$since_ref" >&2
    exit 1
  fi
elif [[ "$seen_since" != true ]] && [[ "$in_git_repo" == true ]] && [[ -n "$to_commit" ]]; then
  current_tag="v${version}"
  while IFS= read -r tag; do
    [[ -z "$tag" ]] && continue
    if [[ "$version" != "unreleased" ]] && [[ "$tag" == "$current_tag" ]]; then
      continue
    fi
    if git merge-base --is-ancestor "$tag" "$to_commit" 2>/dev/null; then
      since_ref="$tag"
      break
    fi
  done < <(git tag --list 'v*' --sort=-v:refname)
fi

if [[ -z "$to_ref" ]] && [[ ! -d "changelog.d" ]]; then
  printf 'ERROR: changelog.d/ directory does not exist.\n' >&2
  exit 1
fi

read_fragment() {
  local path="$1"
  if [[ -n "$to_ref" ]]; then
    git show "${to_ref}:${path}"
  else
    cat "$path"
  fi
}

# Validate all changelog.d/*.md fragments at target tree (empty files & duplicate numeric prefixes).
declare -a all_fragments=()
if [[ -n "$to_ref" ]]; then
  mapfile -t all_fragments < <(git ls-tree --name-only "$to_ref" changelog.d/ | grep -E '^changelog\.d/[^/]+\.md$' | LC_ALL=C sort || true)
else
  mapfile -t all_fragments < <(find changelog.d -maxdepth 1 -type f -name '*.md' | LC_ALL=C sort || true)
fi

if (( ${#all_fragments[@]} == 0 )); then
  printf 'ERROR: No .md fragments found in changelog.d/.\n' >&2
  exit 1
fi

declare -A seen_prefixes=()
for file in "${all_fragments[@]}"; do
  if [[ -z "$(read_fragment "$file" | tr -d '[:space:]')" ]]; then
    printf 'ERROR: Changelog fragment is empty: %s\n' "$file" >&2
    exit 1
  fi

  if [[ -z "$to_ref" ]]; then
    name="$(basename "$file")"
    if [[ "$name" =~ ^([0-9]+)- ]]; then
      prefix="${BASH_REMATCH[1]}"
      canonical_prefix="${prefix#"${prefix%%[!0]*}"}"
      canonical_prefix="${canonical_prefix:-0}"
      if [[ -n "${seen_prefixes[$canonical_prefix]+x}" ]]; then
        printf 'ERROR: Duplicate numeric changelog prefix "%s": %s and %s.\n' "$prefix" "${seen_prefixes[$canonical_prefix]}" "$file" >&2
        printf '       Use descriptive subject names (without numeric prefixes) for new changelog.d/ fragments.\n' >&2
        exit 1
      fi
      seen_prefixes["$canonical_prefix"]="$file"
    fi
  fi
done

declare -a selected_fragments=()
if [[ -z "$since_ref" ]] || [[ "$since_ref" == "none" ]]; then
  selected_fragments=("${all_fragments[@]}")
else
  declare -a raw_selected=()
  if [[ -n "$to_ref" ]]; then
    mapfile -t raw_selected < <(git diff -M --diff-filter=A --name-only "$since_ref" "$to_ref" -- changelog.d/ | grep -E '^changelog\.d/[^/]+\.md$' || true)
  else
    mapfile -t raw_selected < <(
      {
        git diff -M --diff-filter=A --name-only "$since_ref" -- changelog.d/
        git ls-files --others --exclude-standard -- changelog.d/
      } | grep -E '^changelog\.d/[^/]+\.md$' || true
    )
  fi

  if (( ${#raw_selected[@]} > 0 )); then
    mapfile -t selected_fragments < <(printf '%s\n' "${raw_selected[@]}" | LC_ALL=C sort -u)
  fi
fi

if (( ${#selected_fragments[@]} == 0 )); then
  range_desc="${since_ref:-start}..${to_ref:-worktree}"
  printf 'ERROR: No new changelog.d/*.md fragments found for range %s.\n' "$range_desc" >&2
  exit 1
fi

python3 - "$version" "$since_ref" "$to_ref" "${selected_fragments[@]}" <<'PY'
import re
import subprocess
import sys

version = sys.argv[1]
since_ref = sys.argv[2]
to_ref = sys.argv[3]
fragments = sys.argv[4:]

heading_re = re.compile(r"^\s*#{1,6}\s+")
bullet_re = re.compile(r"^[-*]\s+(.*)$")
indented_star_re = re.compile(r"^(\s+)\*\s+(.*)$")

lines_out = []
for path in fragments:
    if to_ref:
        text = subprocess.check_output(
            ["git", "show", f"{to_ref}:{path}"],
            text=True,
            encoding="utf-8",
        )
    else:
        with open(path, "r", encoding="utf-8") as handle:
            text = handle.read()

    emitted_bullet = False
    for raw_line in text.splitlines():
        line = raw_line.rstrip()
        if not line.strip():
            continue
        if heading_re.match(line):
            continue

        bullet_match = bullet_re.match(line)
        if bullet_match:
            lines_out.append(f"- {bullet_match.group(1)}")
            emitted_bullet = True
            continue

        if emitted_bullet and line[0] in (" ", "\t"):
            star_match = indented_star_re.match(line)
            if star_match:
                lines_out.append(f"{star_match.group(1)}- {star_match.group(2)}")
            else:
                lines_out.append(line)
            continue

        lines_out.append(f"- {line.lstrip()}")
        emitted_bullet = True

if not lines_out:
    sys.stderr.write("ERROR: Selected changelog fragments contained no release-note entries.\n")
    sys.exit(1)

if version == "unreleased":
    header = "## kern-contrib unreleased"
    footer = None
else:
    header = f"## kern-contrib v{version}"
    if since_ref and since_ref != "none":
        footer = f"**Full Changelog**: https://github.com/antosubash/kern-contrib/compare/{since_ref}...v{version}"
    else:
        footer = f"**Full Changelog**: https://github.com/antosubash/kern-contrib/commits/v{version}"

output = [header, "", "### What's Changed", "", *lines_out]
if footer:
    output.extend(["", footer])

sys.stdout.write("\n".join(output) + "\n")
PY
