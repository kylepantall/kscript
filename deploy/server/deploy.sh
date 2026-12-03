#!/usr/bin/env bash
# Runs on the orimovo shared server, in /opt/kscript-site. ship.sh copies it
# there with compose.yml and calls it over SSH:
#
#   deploy.sh up <image>
#       Pulls the image and swaps the container to it. If it doesn't pass its
#       health check within a minute the previous image comes back, and it fails.
#   deploy.sh index [keep]
#       Rewrites v/index.json from the version folders, and removes the
#       platform builds (not the language files or SHA256SUMS) of all but the
#       newest [keep] releases (default 10), so the disk doesn't fill.
set -euo pipefail

CONTAINER=kscript-site

cd "$(dirname "$0")"
umask 077
export DOCKER_CONFIG="$PWD/.docker"

compose() { env $(cat .images 2>/dev/null) docker compose -f compose.yml "$@"; }
healthy() { docker exec "$CONTAINER" wget -q -O /dev/null http://127.0.0.1:8080/healthz > /dev/null 2>&1; }
wait_healthy() {
  for _ in $(seq 12); do
    healthy && return 0
    sleep 5
  done
  return 1
}
# Version folders in v/, oldest first (pre-releases sort before their release).
versions() {
  find v -mindepth 1 -maxdepth 1 -type d -printf '%f\n' |
    grep -E '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$' |
    sed 's/-/~/' | sort -V | sed 's/~/-/'
}

case "${1:-}" in
  up)
    image=${2:?image}
    previous=$(cat .images 2>/dev/null || true)
    printf 'IMAGE=%s\n' "$image" > .images
    restore() { if [ -n "$previous" ]; then printf '%s\n' "$previous" > .images; else rm -f .images; fi; }
    if ! compose pull --quiet; then
      echo "::error::Couldn't pull $image." >&2
      restore
      exit 1
    fi
    compose up -d --remove-orphans
    if wait_healthy; then
      echo "$CONTAINER is healthy on $image"
      env -u DOCKER_CONFIG docker image prune -f --filter "until=168h" > /dev/null
      exit 0
    fi
    echo "::error::$CONTAINER didn't pass its health check" >&2
    docker logs --tail 60 "$CONTAINER" >&2 || true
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
      printf '%s\n' "$all" | grep . | sed 's/.*/"&"/' | paste -sd, - | tr -d '\n'
      printf ']}\n'
    } > v/.index.json.new
    chmod 644 v/.index.json.new
    mv v/.index.json.new v/index.json
    if [ -n "$latest" ]; then ln -sfn "$latest" v/.latest.new && mv -T v/.latest.new v/latest; fi
    cat v/index.json
    ;;
  *)
    echo "usage: deploy.sh up <image> | deploy.sh index [keep]" >&2
    exit 2
    ;;
esac
