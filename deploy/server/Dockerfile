# kscript.orimovo.co.uk's front door: nginx serves every release's files at
# /v/<version>/ and its docs at /docs/<version>/ (both live on the server, in
# /opt/kscript-site, and are mounted in), and passes everything else to the
# website, which kscript serve runs in its own container (site/Dockerfile).
# Built with deploy/server as the context: the repo root's .dockerignore is
# for the source kit.
FROM nginxinc/nginx-unprivileged:1.27-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY security-headers.conf /etc/nginx/security-headers.conf
EXPOSE 8080
