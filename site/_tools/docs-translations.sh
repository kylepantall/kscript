#!/usr/bin/env bash
# The docs' translations (site/_docs/locales/<lang>/<group>.json), from the docs this checkout's kscript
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

langs=$(ls site/locales | sed -n 's/\.json$//p' | grep -vx en | paste -sd, -)
args=(docs --translate "$out" --locales site/_docs/locales --langs "$langs")
case "$command" in
  missing) $KSCRIPT "${args[@]}" --missing "$todo" ;;
  import)  $KSCRIPT "${args[@]}" --import "$todo" && rm -f "$todo" ;;
  check)
    $KSCRIPT "${args[@]}" --check || {
      echo "::error::Some of the docs have no translation. Translate them in this pull request (site/_docs/README.md, \"Translating the docs\"): site/_tools/docs-translations.sh missing, fill in each \"t\", then site/_tools/docs-translations.sh import."
      exit 1
    } ;;
esac
