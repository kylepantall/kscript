# kscript.orimovo.co.uk: every KScript release's files at /v/<version>/, with
# /v/latest/ and /v/index.json. The release files live on the server
# (/opt/kscript-site/v, uploaded by ship.sh publish) and are mounted in, so
# this image only holds the nginx config and the front page.
FROM nginxinc/nginx-unprivileged:1.27-alpine
COPY deploy/server/nginx.conf /etc/nginx/conf.d/default.conf
COPY deploy/server/public/ /usr/share/nginx/html/
EXPOSE 8080
