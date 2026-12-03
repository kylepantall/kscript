#!/usr/bin/env bash
# Writes site/assets/releases.json: every published release (not drafts),
# newest first, with its notes and files, for the website's /releases page.
# site.yml runs it before building the website's image, so the page is built
# from GitHub's releases at deploy time and visitors never wait on (or visit)
# GitHub.
#
#   GH_TOKEN=... .github/scripts/site-releases.sh [owner/repo]
#
# One API call per 100 releases, with the workflow's token (1,000 calls an hour
# per repository), retried if GitHub is busy. If GitHub still doesn't answer,
# the copy the live site serves at /assets/releases.json is used instead, so a
# GitHub outage never empties the page; with neither, it fails.
set -euo pipefail

repo=${1:-${GITHUB_REPOSITORY:-kylepantall/kscript}}
out=site/assets/releases.json
live=https://kscript.orimovo.co.uk/assets/releases.json
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT

# Only what the page shows, so the file stays small.
slim='[.[] | select(.draft | not) | {
  tag: .tag_name,
  version: (.tag_name | ltrimstr("v")),
  name,
  prerelease,
  published_at,
  notes: (.body // ""),
  files: [.assets[] | {name, size, url: .browser_download_url}]
}]'

fetch() {
  local page=1 got
  : > "$tmp/pages"
  while :; do
    got=$(gh api "repos/$repo/releases?per_page=100&page=$page") || return 1
    printf '%s\n' "$got" >> "$tmp/pages"
    [ "$(jq length <<< "$got")" -lt 100 ] && break
    page=$((page + 1))
  done
  jq -s "add | $slim" "$tmp/pages" > "$tmp/releases.json"
}

for attempt in 1 2 3 4; do
  if fetch; then
    mv "$tmp/releases.json" "$out"
    echo "Wrote $out: $(jq length "$out") releases, newest $(jq -r '.[0].tag // "none"' "$out")."
    exit 0
  fi
  echo "GitHub didn't answer (attempt $attempt); trying again." >&2
  sleep $((attempt * 5))
done

if curl -fsS --retry 3 -o "$tmp/live.json" "$live" && jq -e 'type == "array"' "$tmp/live.json" > /dev/null; then
  mv "$tmp/live.json" "$out"
  echo "::warning::GitHub's releases API didn't answer, so the releases page keeps the copy the site already serves ($(jq length "$out") releases)."
  exit 0
fi
echo "::error::Couldn't read the releases from GitHub or from $live." >&2
exit 1
