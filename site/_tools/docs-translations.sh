#!/usr/bin/env bash
# The docs' translations (site/_docs/translations.json), from the docs this checkout's kscript
# writes. See site/_docs/README.md, "Translating the docs".
#
#   site/_tools/docs-translations.sh missing   writes what has no translation yet to
#                                              docs-translations.todo.json
#   site/_tools/docs-translations.sh import    adds the translations filled in there
#   site/_tools/docs-translations.sh check     fails while anything has no translation (CI runs this)
#
# KSCRIPT is the kscript to run (default: build this checkout and run KScriptApp). DOCS_OUT is
# where the English docs are written (default: a folder under the system's temp folder).
set -euo pipefail
cd "$(dirname "$0")/../.."

command=${1:-}
case "$command" in missing|import|check) ;; *) echo "usage: $0 missing|import|check" >&2; exit 2 ;; esac
todo=docs-translations.todo.json

if [ -z "${KSCRIPT:-}" ]; then
  dotnet build KScriptApp/KScriptApp.csproj --configuration Release --nologo -v quiet > /dev/null
  KSCRIPT="dotnet $PWD/KScriptApp/bin/Release/net8.0/KScript.dll"
fi
out=${DOCS_OUT:-${TMPDIR:-/tmp}/kscript-docs-translations}
rm -rf "$out"
$KSCRIPT docs --export-to "$out" --config site/_docs/export.json > /dev/null

[ -d site/_tools/node_modules ] || (cd site/_tools && npm ci --silent)
langs=$(ls site/locales | sed -n 's/\.json$//p' | grep -vx en | paste -sd, -)
args=(--in "$out" --langs "$langs" --cache site/_docs/translations.json --product KScript --json-script assets/search.js:t,s,d)
case "$command" in
  missing) node site/_tools/translate-site.mjs "${args[@]}" --missing "$todo" ;;
  import)  node site/_tools/translate-site.mjs "${args[@]}" --import "$todo" && rm -f "$todo" ;;
  check)   node site/_tools/translate-site.mjs "${args[@]}" --check ;;
esac
