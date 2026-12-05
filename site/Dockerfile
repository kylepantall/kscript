# The KScript website, served by kscript serve. deploy/server's nginx sits in
# front of it, and serves the release files (/v/) and the docs (/docs/) itself.
# Built by site.yml with site/ as the context.
FROM debian:bookworm-slim

RUN apt-get update \
  && apt-get install -y --no-install-recommends ca-certificates curl libicu72 \
  && rm -rf /var/lib/apt/lists/*

# The kscript CLI, from the latest release (site.yml passes the one it deploys).
ARG KSCRIPT_VERSION=latest
RUN curl -fsSL https://raw.githubusercontent.com/kylepantall/kscript/master/install.sh \
  | KSCRIPT_VERSION=$KSCRIPT_VERSION KSCRIPT_INSTALL=/opt/kscript KSCRIPT_NO_MODIFY_PATH=1 sh
ENV PATH="/opt/kscript/bin:$PATH" KSCRIPT_SERVE_IN_DOCKER=1

WORKDIR /app
COPY . .
RUN kscript check .

EXPOSE 8080
CMD ["kscript", "serve", "--env", "production", "--host", "0.0.0.0", "--port", "8080"]
