# kscript.orimovo.co.uk: every KScript release's files at /v/<version>/, with
# /v/latest/ and /v/index.json. The release files live on the server
# (/opt/kscript-site/v, uploaded by ship.sh publish) and are mounted in, so
# this image only holds the nginx config and the website (site/, which
# site.yml builds into public/ first). Built with
# deploy/server as the context: the repo root's .dockerignore is for the source kit.
FROM nginxinc/nginx-unprivileged:1.27-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY public/ /usr/share/nginx/html/
EXPOSE 8080
