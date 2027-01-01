#!/usr/bin/env bash
set -euo pipefail

bump="patch"
version_override=""
current_override=""
has_current_override=false

while (( $# > 0 )); do
  case "$1" in
    --bump)
      if (( $# < 2 )) || [[ -z "$2" ]]; then
        printf 'ERROR: --bump requires a value (patch, minor, or major).\n' >&2
        exit 2
      fi
      bump="$2"
      shift 2
      ;;
    --bump=*)
      bump="${1#--bump=}"
      if [[ -z "$bump" ]]; then
        printf 'ERROR: --bump requires a value (patch, minor, or major).\n' >&2
        exit 2
      fi
      shift
      ;;
    --version)
      if (( $# < 2 )) || [[ -z "$2" ]]; then
        printf 'ERROR: --version requires a non-empty SemVer value.\n' >&2
        exit 2
      fi
      version_override="$2"
      shift 2
      ;;
    --version=*)
      version_override="${1#--version=}"
      if [[ -z "$version_override" ]]; then
        printf 'ERROR: --version requires a non-empty SemVer value.\n' >&2
        exit 2
      fi
      shift
      ;;
    --current)
      if (( $# < 2 )) || [[ -z "$2" ]]; then
        printf 'ERROR: --current requires a value (X.Y.Z, vX.Y.Z, or none).\n' >&2
        exit 2
      fi
      current_override="$2"
      has_current_override=true
      shift 2
      ;;
    --current=*)
      current_override="${1#--current=}"
      if [[ -z "$current_override" ]]; then
        printf 'ERROR: --current requires a value (X.Y.Z, vX.Y.Z, or none).\n' >&2
        exit 2
      fi
      has_current_override=true
      shift
      ;;
    *)
      printf 'ERROR: Unknown argument: %s\n' "$1" >&2
      printf 'Usage: %s [--bump patch|minor|major] [--version <X.Y.Z>] [--current <X.Y.Z|vX.Y.Z|none>]\n' "$0" >&2
      exit 2
      ;;
  esac
done

case "$bump" in
  patch|minor|major)
    ;;
  *)
    printf 'ERROR: Invalid bump type "%s". Expected patch, minor, or major.\n' "$bump" >&2
    exit 2
    ;;
esac

semver_re='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z.-]+)?$'
core_re='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z.-]+)?$'

if [[ -n "$version_override" ]]; then
  if [[ ! "$version_override" =~ $semver_re ]]; then
    printf 'ERROR: Invalid SemVer override "%s".\n' "$version_override" >&2
    exit 2
  fi
  printf '%s\n' "$version_override"
  exit 0
fi

current=""
if [[ "$has_current_override" == "true" ]]; then
  current="$current_override"
else
  current="$(git tag -l 'v[0-9]*.[0-9]*.[0-9]*' --sort=-v:refname | head -n 1 || true)"
fi

if [[ -z "$current" || "$current" == "none" ]]; then
  initial_version=""
  if [[ -f "Directory.Build.props" ]]; then
    initial_version="$(sed -n 's/.*<VersionPrefix>\([^<]*\)<\/VersionPrefix>.*/\1/p' Directory.Build.props | head -n 1 | tr -d '[:space:]')"
  fi
  if [[ -z "$initial_version" ]]; then
    initial_version="0.0.1"
  fi
  if [[ ! "$initial_version" =~ $semver_re ]]; then
    printf 'ERROR: Invalid initial VersionPrefix "%s".\n' "$initial_version" >&2
    exit 2
  fi
  printf '%s\n' "$initial_version"
  exit 0
fi

normalized="${current#v}"
if [[ ! "$normalized" =~ $core_re ]]; then
  printf 'ERROR: Invalid current version "%s". Expected X.Y.Z, vX.Y.Z, or none.\n' "$current" >&2
  exit 2
fi

major="${BASH_REMATCH[1]}"
minor="${BASH_REMATCH[2]}"
patch="${BASH_REMATCH[3]}"

case "$bump" in
  patch)
    printf '%d.%d.%d\n' "$major" "$minor" "$((patch + 1))"
    ;;
  minor)
    printf '%d.%d.0\n' "$major" "$((minor + 1))"
    ;;
  major)
    printf '%d.0.0\n' "$((major + 1))"
    ;;
esac
