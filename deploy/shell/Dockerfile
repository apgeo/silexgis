# SPDX-License-Identifier: AGPL-3.0-or-later
#
# A runner for the commands of a repository's pipeline file: the image the operator chose, with two
# small static programs put into it and nothing else. Built from the server directory
# (docker-compose.shell.yml does this):
#   docker build -f deploy/shell/Dockerfile --build-arg SILEXGIS_SHELL_IMAGE=name@sha256:… server
#
# The image needs /bin/sh and whatever the commands are to use; put no secret into it, because every
# command can read all of it. It is named by its digest, so that what was looked at is what runs.
# The runner has to be the container's first process and has to be started anew when it ends, which it
# does after every job: run it as the overlay does, with a restart policy and without an init.
ARG SILEXGIS_SHELL_IMAGE

FROM ubuntu:26.04 AS launcher
RUN apt-get update \
    && apt-get install -y --no-install-recommends gcc libc6-dev linux-libc-dev \
    && rm -rf /var/lib/apt/lists/*
COPY native/compile-launch/compile-launch.c native/shell-serve/shell-serve.c /src/
RUN for program in compile-launch shell-serve; do \
        gcc -std=c17 -O2 -static -Wall -Wextra -Werror -D_FORTIFY_SOURCE=2 -fstack-protector-strong \
            -o "/silexgis-$program" "/src/$program.c" || exit 1; \
    done \
    && /silexgis-compile-launch probe

FROM ${SILEXGIS_SHELL_IMAGE}
ARG SILEXGIS_SHELL_IMAGE
USER 0:0
COPY --from=launcher /silexgis-compile-launch /silexgis-shell-serve /usr/local/bin/
# The runner says which image it was built from, and the application uses it only when that is the
# image its settings name. The runner has an account of its own, 1655, because the kernel counts some
# things per account and not per container, and commands that used them up would take them from the
# application. /work belongs to the application's account, 1654, and its group, which is the runner's
# too, so that each can remove what the other made, whichever container mounts the volume first.
RUN case "$SILEXGIS_SHELL_IMAGE" in \
        *@sha256:????????????????????????????????????????????????????????????????) ;; \
        *) echo "SILEXGIS_SHELL_IMAGE has to name the image by its digest: name@sha256:…" >&2; exit 1 ;; \
    esac \
    && printf '%s' "$SILEXGIS_SHELL_IMAGE" > /etc/silexgis-shell-image \
    && mkdir -p /work && chown 1654:1654 /work && chmod 770 /work
USER 1655:1654
ENTRYPOINT ["/usr/local/bin/silexgis-shell-serve", "/work"]
CMD []
