#!/usr/bin/env bash
# Runs on the CI runner, against the orimovo shared server (OVH):
#
#   ship.sh up <image> <web-image>
#       Copies compose.yml and deploy.sh to /opt/kscript-site, logs the server
#       in to ghcr.io for the pull, and runs `deploy.sh up` there.
#   ship.sh publish <version> <dir>
#       Uploads <dir> (a release's files) to /v/<version>/, then rewrites
#       /v/index.json and points /v/latest/ at the newest release.
#   ship.sh docs <version> <dir>
#       Uploads <dir> (the release's kscript docs --export-to) to /docs/<version>/,
#       then rewrites /docs/versions.json and points /docs/latest/ at the newest.
#
# Needs DROPLET_SSH_KEY (a private key the server's ubuntu user accepts; it is
# in the docker group; DROPLET_USER overrides the user) and DROPLET_HOST; `up`
# also GHCR_USER and GHCR_TOKEN. DROPLET_KNOWN_HOSTS pins the server's host key
# (without it the key is taken on first use, with a warning).
set -euo pipefail

APP=kscript-site
: "${DROPLET_SSH_KEY:?Set the DROPLET_SSH_KEY secret}" "${DROPLET_HOST:?Set the DROPLET_HOST variable}"
here=$(cd "$(dirname "$0")" && pwd)

dir=$(mktemp -d)
trap 'rm -rf "$dir"' EXIT
printf '%s\n' "$DROPLET_SSH_KEY" > "$dir/key"
chmod 600 "$dir/key"
if [ -n "${DROPLET_KNOWN_HOSTS:-}" ]; then
  printf '%s\n' "$DROPLET_KNOWN_HOSTS" > "$dir/known_hosts"
else
  echo "::warning::No DROPLET_KNOWN_HOSTS variable: trusting the server's host key on first use." >&2
  ssh-keyscan -T 15 "$DROPLET_HOST" > "$dir/known_hosts" 2>/dev/null
fi
opts=(-i "$dir/key" -o IdentitiesOnly=yes -o BatchMode=yes -o UserKnownHostsFile="$dir/known_hosts" -o StrictHostKeyChecking=yes)
user=${DROPLET_USER:-ubuntu}
on() { ssh "${opts[@]}" "$user@$DROPLET_HOST" "$@"; }

sync_files() {
  on "sudo install -d -o \"\$(id -un)\" -g \"\$(id -gn)\" -m 700 /opt/$APP && mkdir -p /opt/$APP/.docker && install -d -m 755 /opt/$APP/v /opt/$APP/docs" < /dev/null
  scp -q "${opts[@]}" "$here/compose.yml" "$here/deploy.sh" "$here/index.kscript" "$user@$DROPLET_HOST:/opt/$APP/"
  on "chmod 700 /opt/$APP/deploy.sh" < /dev/null
}

case "${1:-}" in
  up)
    image=${2:?image} web_image=${3:?web image}
    : "${GHCR_USER:?}" "${GHCR_TOKEN:?}"
    sync_files
    printf '%s' "$GHCR_TOKEN" | on "DOCKER_CONFIG=/opt/$APP/.docker docker login ghcr.io -u '$GHCR_USER' --password-stdin > /dev/null"
    on "/opt/$APP/deploy.sh up '$image' '$web_image'" < /dev/null
    ;;
  publish|docs)
    version=${2:?version} dist=${3:?dir}
    [[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || { echo "Not a version: $version" >&2; exit 2; }
    v=/opt/$APP/$([ "$1" = docs ] && echo docs || echo v)
    sync_files
    on "rm -rf $v/.incoming-$version && install -d -m 755 $v/.incoming-$version" < /dev/null
    # One tar stream over one connection: scp -r pays a round trip per file, and
    # the docs in every language are thousands of files (47 minutes for 0.59.0).
    # Text compresses well; a release's files are already compressed.
    z=$([ "$1" = docs ] && echo z || true)
    tar -C "$dist" -c${z}f - . | on "tar -x${z}f - --no-same-owner -C $v/.incoming-$version"
    on "set -e; cd $v; find .incoming-$version -type d -exec chmod 755 {} +; find .incoming-$version -type f -exec chmod 644 {} +
      rm -rf $version; mv .incoming-$version $version
      /opt/$APP/deploy.sh index" < /dev/null
    ;;
  *)
    echo "usage: ship.sh up <image> <web-image> | ship.sh publish|docs <version> <dir>" >&2
    exit 2
    ;;
esac
