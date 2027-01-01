#!/usr/bin/env bash
# Exercises notices.cs against a made-up program and base image: what it writes, and the two things it refuses.
# Runs in this repository's CI and from a shell; needs the .NET 10 SDK or later.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failures=0

# package <id> <version> <license element> [<file>]
package() {
  local folder="$work/packages/$1/$2"
  mkdir -p "$folder"
  echo "<package><metadata><id>$1</id><authors>Someone</authors>$3</metadata></package>" > "$folder/$1.nuspec"
  [ -z "${4:-}" ] || echo "the text of $1" > "$folder/$4"
}
package named 1.0.0 '<license type="expression">MIT</license>' NOTICE.txt
package own 2.0.0 '<license type="file">LICENSE.txt</license>' LICENSE.txt
package strange 3.0.0 '<license type="expression">Strange-1.0</license>'
package silent 4.0.0 ''

mkdir -p "$work/base/doc/libc6" "$work/base/doc/zlib1g" "$work/free/doc/zlib1g"
printf 'Package: libc6\nVersion: 2.0-1\nSource: glibc (2.0-0)\nDescription: a library\n more: of it\n\n' > "$work/base/status"
printf 'Package: zlib1g\nVersion: 1.3\n\n' | tee -a "$work/base/status" > "$work/free/status"
echo 'GNU Lesser General Public License' > "$work/base/doc/libc6/copyright"
echo 'zlib' | tee "$work/base/doc/zlib1g/copyright" > "$work/free/doc/zlib1g/copyright"

# run <expected exit> <base> <description> <package/version>...
run() {
  local expected="$1" base="$2" what="$3" status=0 libraries='"program/1.0.0": {"type": "project"}'
  shift 3
  for one in "$@"; do libraries="$libraries, \"$one\": {\"type\": \"package\"}"; done
  echo "{\"libraries\": {$libraries}}" > "$work/program.deps.json"
  rm -rf "$work/out"
  NUGET_PACKAGES="$work/packages" "$work/bin/notices" program "$work/program.deps.json" "$work/out" base:1 "$work/$base" > "$work/said" 2>&1 || status=$?
  if { [ "$status" -eq 0 ] && [ "$expected" != 0 ]; } || { [ "$status" -ne 0 ] && [ "$expected" = 0 ]; }; then
    echo "FAIL: $what"; sed 's/^/    /' "$work/said"; failures=$((failures + 1))
  else
    echo "ok: $what"
  fi
}

# has <file> <text>
has() {
  if grep -qF -- "$2" "$work/out/$1"; then echo "ok: $1 says $2"; else echo "FAIL: $1 does not say $2"; failures=$((failures + 1)); fi
}

dotnet build "$here/notices.cs" -o "$work/bin" > "$work/build" || { cat "$work/build"; exit 1; }

run 0 base 'a program and a base image are written down' named/1.0.0 own/2.0.0
has THIRD-PARTY.md '| named 1.0.0 | MIT | Someone |'
has THIRD-PARTY.md '| own 2.0.0 | its own, in texts/ | Someone |'
has texts/own.LICENSE.txt 'the text of own'
has texts/named.NOTICE.txt 'the text of named'
has named/MIT.txt 'MIT License'
has named/base-image/GPL-3.0.txt 'GNU GENERAL PUBLIC LICENSE'
has BASE-IMAGE.md 'built on base:1, unmodified'
has BASE-IMAGE.md '| libc6 | 2.0-1 | https://launchpad.net/ubuntu/+source/glibc/2.0-0 | yes |'
has BASE-IMAGE.md '| zlib1g | 1.3 | https://launchpad.net/ubuntu/+source/zlib1g/1.3 |  |'
run 1 base 'a license whose text is not here is refused' strange/3.0.0
run 1 base 'a package that says no license is refused' silent/4.0.0
run 1 free 'a base image read as having no GPL package is refused' named/1.0.0

[ "$failures" -eq 0 ] || { echo "$failures failed"; exit 1; }
