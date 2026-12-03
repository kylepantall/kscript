#!/usr/bin/env bash
# Runs on the orimovo shared server, in /opt/kscript-site. ship.sh copies it
# there with compose.yml and calls it over SSH:
#
#   deploy.sh up <image> <web-image>
#       Pulls the images (nginx, and the website's kscript serve) and swaps the
#       containers to them. If the site doesn't pass its health check within a
#       minute, the previous images come back, and it fails.
#   deploy.sh index [keep]
#       Rewrites v/index.json and docs/versions.json from the version folders,
#       points v/latest/ and docs/latest/ at the newest release, and removes the
#       platform builds (not the language files or SHA256SUMS) of all but the
#       newest [keep] releases (default 10), so the disk doesn't fill.
set -euo pipefail

CONTAINER=kscript-site

cd "$(dirname "$0")"
umask 077
export DOCKER_CONFIG="$PWD/.docker"

compose() { env $(cat .images 2>/dev/null) docker compose -f compose.yml "$@"; }
# nginx answers, and so does the website behind it.
healthy() {
  docker exec "$CONTAINER" wget -q -O /dev/null http://127.0.0.1:8080/healthz > /dev/null 2>&1 &&
    docker exec "$CONTAINER" wget -q -O /dev/null http://127.0.0.1:8080/ > /dev/null 2>&1
}
wait_healthy() {
  for _ in $(seq 12); do
    healthy && return 0
    sleep 5
  done
  return 1
}
# Version folders in v/ (or docs/), oldest first (pre-releases sort before their release).
# The release folders in v/ (or the folder given), oldest first. None is fine:
# grep finding nothing mustn't stop the script (set -e with pipefail), as it did
# when the first release was published before any docs were.
versions() {
  find "${1:-v}" -mindepth 1 -maxdepth 1 -type d -printf '%f\n' |
    { grep -E '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$' || true; } |
    sed 's/-/~/' | sort -V | sed 's/~/-/'
}

case "${1:-}" in
  up)
    image=${2:?image} web_image=${3:?web image}
    # Signs the website's live blocks, so they keep working across restarts.
    if [ ! -s .secret ]; then printf 'KSCRIPT_SECRET=%s\n' "$(head -c 48 /dev/urandom | base64 | tr -d '\n/+=')" > .secret; fi
    install -d -m 755 v docs
    previous=$(cat .images 2>/dev/null || true)
    printf 'IMAGE=%s\nWEB_IMAGE=%s\n' "$image" "$web_image" > .images
    restore() { if [ -n "$previous" ]; then printf '%s\n' "$previous" > .images; else rm -f .images; fi; }
    # The images before the website moved to kscript serve had no WEB_IMAGE: nothing to go back to.
    case "$previous" in *WEB_IMAGE=*) ;; *) previous= ;; esac
    if ! compose pull --quiet; then
      echo "::error::Couldn't pull $image or $web_image." >&2
      restore
      exit 1
    fi
    compose up -d --remove-orphans
    if wait_healthy; then
      echo "$CONTAINER is healthy on $image, with the website on $web_image"
      env -u DOCKER_CONFIG docker image prune -f --filter "until=168h" > /dev/null
      exit 0
    fi
    echo "::error::$CONTAINER didn't pass its health check" >&2
    docker logs --tail 60 "$CONTAINER" >&2 || true
    docker logs --tail 60 kscript-web >&2 || true
    restore
    if [ -n "$previous" ]; then compose up -d --remove-orphans && wait_healthy && echo "Rolled back to $previous" >&2; fi
    exit 1
    ;;
  index)
    keep=${2:-10}
    all=$(versions)
    latest=$(printf '%s\n' "$all" | grep -v -- - | tail -1 || true)
    old=$(printf '%s\n' "$all" | head -n -"$keep")
    for v in $old; do
      find "v/$v" -maxdepth 1 -type f \( -name '*.tar.gz' -o -name '*.zip' \) -delete
    done
    {
      printf '{"latest":"%s","versions":[' "$latest"
      printf '%s\n' "$all" | { grep . || true; } | sed 's/.*/"&"/' | paste -sd, - | tr -d '\n'
      printf ']}\n'
    } > v/.index.json.new
    chmod 644 v/.index.json.new
    mv v/.index.json.new v/index.json
    if [ -n "$latest" ]; then ln -sfn "$latest" v/.latest.new && mv -T v/.latest.new v/latest; fi
    cat v/index.json
    # The docs' version picker reads docs/versions.json.
    install -d -m 755 docs
    docs=$(versions docs)
    docs_latest=$(printf '%s\n' "$docs" | grep -v -- - | tail -1 || true)
    {
      printf '{"latest":"%s","versions":[' "$docs_latest"
      printf '%s\n' "$docs" | { grep . || true; } | tac | sed 's/.*/"&"/' | paste -sd, - | tr -d '\n'
      printf ']}\n'
    } > docs/.versions.json.new
    chmod 644 docs/.versions.json.new
    mv docs/.versions.json.new docs/versions.json
    if [ -n "$docs_latest" ]; then ln -sfn "$docs_latest" docs/.latest.new && mv -T docs/.latest.new docs/latest; fi
    cat docs/versions.json
    ;;
  *)
    echo "usage: deploy.sh up <image> <web-image> | deploy.sh index [keep]" >&2
    exit 2
    ;;
esac
