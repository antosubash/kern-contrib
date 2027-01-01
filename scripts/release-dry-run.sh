#!/usr/bin/env bash
set -euo pipefail

# Runs every kern-contrib release step except publishing to NuGet.org or creating a GitHub Release.
# Usage: bash scripts/release-dry-run.sh [--version <semver>] [--output <nupkg-dir>] [--use-local-kern <true|false>]

release_version=""
output_dir=""
use_local_kern=""
temp_dir=""

while (( $# > 0 )); do
  case "$1" in
    --version)
      if (( $# < 2 )) || [[ -z "$2" ]] || [[ "$2" == --* ]]; then
        printf 'ERROR: --version requires a non-empty value.\n' >&2
        exit 2
      fi
      release_version="$2"
      shift 2
      ;;
    --version=*)
      release_version="${1#--version=}"
      shift
      ;;
    --output)
      if (( $# < 2 )) || [[ -z "$2" ]] || [[ "$2" == --* ]]; then
        printf 'ERROR: --output requires a non-empty directory path.\n' >&2
        exit 2
      fi
      output_dir="$2"
      shift 2
      ;;
    --output=*)
      output_dir="${1#--output=}"
      shift
      ;;
    --use-local-kern)
      if (( $# < 2 )) || [[ -z "$2" ]] || [[ "$2" == --* ]]; then
        printf 'ERROR: --use-local-kern requires true or false.\n' >&2
        exit 2
      fi
      use_local_kern="$2"
      shift 2
      ;;
    --use-local-kern=*)
      use_local_kern="${1#--use-local-kern=}"
      shift
      ;;
    *)
      printf 'ERROR: Unknown argument: %s\n' "$1" >&2
      printf 'Usage: %s [--version <semver>] [--output <nupkg-dir>] [--use-local-kern <true|false>]\n' "$0" >&2
      exit 2
      ;;
  esac
done

cleanup() {
  if [[ -n "$temp_dir" && -d "$temp_dir" ]]; then
    rm -rf "$temp_dir"
  fi
}
trap cleanup EXIT

if [[ -z "$output_dir" ]]; then
  temp_dir="$(mktemp -d "${TMPDIR:-/tmp}/kern-contrib-release-dry-run.XXXXXX")"
  output_dir="$temp_dir/nupkgs"
fi
mkdir -p "$output_dir"

EXPECTED_PACKAGES=(
  Kern.Contrib.Admin
  Kern.Contrib.Teams
  Kern.Contrib.Sharing
  Kern.Contrib.Monitor
  Kern.Contrib.Analytics
  Kern.Contrib.ML
  Kern.Contrib.Pages
  Kern.Contrib.Content
)

printf '==> [1/3] Validating package list sync, changelog assembly (--dry-run), and version bump rules...\n'
python3 - "${EXPECTED_PACKAGES[@]}" <<'PY'
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

expected = sys.argv[1:]
expected_set = sorted(expected)
if len(expected_set) != len(set(expected_set)):
    sys.stderr.write("ERROR: EXPECTED_PACKAGES contains duplicate entries.\n")
    sys.exit(1)

discovered = []
for csproj in sorted(Path("src").glob("*/*.csproj")):
    tree = ET.parse(csproj)
    root = tree.getroot()
    is_packable = True
    package_id = csproj.stem
    for elem in root.iter():
        tag = elem.tag.rsplit("}", 1)[-1]
        if tag == "IsPackable" and elem.text and elem.text.strip().lower() == "false":
            is_packable = False
        elif tag == "PackageId" and elem.text and elem.text.strip():
            package_id = elem.text.strip()
    if is_packable:
        discovered.append(package_id)

discovered_set = sorted(discovered)
if discovered_set != expected_set:
    missing = sorted(set(discovered_set) - set(expected_set))
    extra = sorted(set(expected_set) - set(discovered_set))
    sys.stderr.write("ERROR: EXPECTED_PACKAGES in scripts/release-dry-run.sh is out of sync with packable src/*/*.csproj projects.\n")
    if missing:
        sys.stderr.write(f"  Missing from EXPECTED_PACKAGES: {', '.join(missing)}\n")
    if extra:
        sys.stderr.write(f"  Extra in EXPECTED_PACKAGES: {', '.join(extra)}\n")
    sys.exit(1)

expected_count = len(expected_set)
workflow_path = Path(".github/workflows/release.yml")
workflow_text = workflow_path.read_text(encoding="utf-8")
checks = [
    ("step title", r"(?:Pack|Verify) all (\d+) Kern\.Contrib\.\* packages"),
    ("count assertion", r'\[\[\s*"\$count"\s*!=\s*"(\d+)"\s*\]\]'),
    ("error message", r"Expected (\d+) Kern\.Contrib\.\*"),
]
for label, pattern in checks:
    matches = re.findall(pattern, workflow_text)
    if not matches:
        sys.stderr.write(f"ERROR: Could not find package count {label} in {workflow_path}.\n")
        sys.exit(1)
    for match in matches:
        if int(match) != expected_count:
            sys.stderr.write(
                f"ERROR: {workflow_path} {label} specifies {match} packages, expected {expected_count} to match EXPECTED_PACKAGES and src/*/*.csproj.\n"
            )
            sys.exit(1)

print(f"    OK: {expected_count} packable src/*/*.csproj projects match EXPECTED_PACKAGES and {workflow_path}.")
PY

if [[ -n "$release_version" ]]; then
  bash scripts/assemble-changelog.sh --dry-run --version "$release_version" > /dev/null
else
  bash scripts/assemble-changelog.sh --dry-run > /dev/null
fi
if bash scripts/assemble-changelog.sh --bogus > /dev/null 2>&1; then
  printf 'ERROR: assemble-changelog.sh must reject unknown flag --bogus.\n' >&2
  exit 1
fi

if [[ "$(bash scripts/next-version.sh --current none --bump patch)" != "0.0.1" ]]; then
  printf 'ERROR: next-version.sh initial version must be 0.0.1.\n' >&2
  exit 1
fi
if [[ "$(bash scripts/next-version.sh --current v0.0.1 --bump patch)" != "0.0.2" ]]; then
  printf 'ERROR: next-version.sh patch bump from v0.0.1 must be 0.0.2.\n' >&2
  exit 1
fi
if [[ "$(bash scripts/next-version.sh --current v0.0.1 --bump minor)" != "0.1.0" ]]; then
  printf 'ERROR: next-version.sh minor bump from v0.0.1 must be 0.1.0.\n' >&2
  exit 1
fi

if [[ -z "$release_version" ]]; then
  release_version="$(sed -n 's/.*<VersionPrefix>\([^<]*\)<\/VersionPrefix>.*/\1/p' Directory.Build.props | head -n 1 | tr -d '[:space:]')"
  release_version="${release_version:-0.0.1}"
fi

pack_args=(
  -c Release
  -o "$output_dir"
  "-p:VersionPrefix=$release_version"
)
if [[ -n "$use_local_kern" ]]; then
  pack_args+=("-p:UseLocalKern=$use_local_kern")
fi

printf '==> [2/3] Packing %d Kern.Contrib.* packages (version %s)...\n' "${#EXPECTED_PACKAGES[@]}" "$release_version"
rm -f "$output_dir"/Kern.Contrib.*.nupkg
for pkg in "${EXPECTED_PACKAGES[@]}"; do
  dotnet pack "src/$pkg/$pkg.csproj" "${pack_args[@]}"
done

printf '==> [3/3] Verifying packed .nupkg artifacts and nuspec metadata...\n'
python3 - "$output_dir" "$release_version" "${EXPECTED_PACKAGES[@]}" <<'PY'
import sys
import zipfile
import xml.etree.ElementTree as ET
from pathlib import Path

out_dir = Path(sys.argv[1])
version = sys.argv[2]
expected = sys.argv[3:]

for pkg in expected:
    nupkg = out_dir / f"{pkg}.{version}.nupkg"
    if not nupkg.is_file():
        sys.stderr.write(f"ERROR: Missing expected package {nupkg}\n")
        sys.exit(1)
    with zipfile.ZipFile(nupkg, "r") as zf:
        names = set(zf.namelist())
        if "README.md" not in names:
            sys.stderr.write(f"ERROR: {nupkg.name} is missing README.md\n")
            sys.exit(1)
        nuspec_names = [n for n in names if n.endswith(".nuspec")]
        if len(nuspec_names) != 1:
            sys.stderr.write(f"ERROR: {nupkg.name} has unexpected nuspec count: {nuspec_names}\n")
            sys.exit(1)
        root = ET.fromstring(zf.read(nuspec_names[0]))
        deps = [
            (elem.attrib.get("id", ""), elem.attrib.get("version", ""))
            for elem in root.iter()
            if elem.tag.rsplit("}", 1)[-1] == "dependency"
        ]
        kern_deps = [d for d in deps if d[0].startswith("Kern.")]
        if not kern_deps:
            sys.stderr.write(f"ERROR: {nupkg.name} declares no Kern.* dependencies in nuspec.\n")
            sys.exit(1)
        print(f"    OK: {nupkg.name} ({len(kern_deps)} Kern.* dependencies, README.md present)")
PY

printf 'OK: release dry-run succeeded for version %s.\n' "$release_version"
