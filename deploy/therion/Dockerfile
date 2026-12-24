# SPDX-License-Identifier: AGPL-3.0-or-later
#
# The survey compiler service: Therion, the TeX and MetaPost programs it draws with, the sandbox it
# starts them through, and the small web service the application hands a project to.
#
# Built from the server directory, so the service is compiled from the same sources as the
# application (docker-compose.therion.yml does this):
#   docker build -f deploy/therion/Dockerfile server
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/SilexGis.TherionService -c Release -o /app/publish

# The compiler and what it runs, on the Ubuntu release whose Therion (6.3.4) is the one the
# application's log reader and its tests are written against; Debian's current release carries
# 6.2. The .NET runtime comes from the same archive. Therion draws maps by writing MetaPost and TeX
# and running them, so both come along; recommended packages do not, which keeps the editors and the
# desktop viewer out. Survex is the exception, though Therion only recommends it: Therion hands the
# centreline to Survex's cavern, and without it the log has no station, shot, length, range or loop
# count, so every figure read from those lines comes out blank. prlimit (util-linux) and timeout
# (coreutils) bound each compile's memory, file sizes and time, and setpriv (util-linux) confines it.
#
# bubblewrap is deliberately absent. Inside a container started with the default security profile
# it cannot make the namespaces its sandbox is built from, and the profile changes that would let it
# (no seccomp filter, no AppArmor profile, an unmasked /proc) weaken the container's own boundary
# towards the host by more than the inner sandbox adds. Here the container is the sandbox: the
# overlay runs it on an internal network with no way out, with a read-only filesystem, no
# capabilities, and limits on memory, processors and processes, and nothing in it is secret — no
# database password, no stored files, none of the application's settings. So the service is told to
# compile without bubblewrap, which the same runner then does with the same limits and an emptied
# environment.
#
# Inside the container each compile is confined with Landlock instead, applied by the compile
# launcher below (or, without it, by setpriv) before Therion starts: it can write only its own run's
# directory and read only the system's programs and settings, so a compile cannot read or change
# another run's files. From Landlock 4 (Linux 6.7) it also refuses a compile every TCP connection
# and listening port — UDP and other socket families are not something Landlock fences; the
# container's internal network is what keeps those in. On a kernel whose Landlock has scopes (Linux
# 6.12 or later) the launcher also keeps a compile from signalling a process outside it, which is
# what lets the service run more than one compile at a time. The launcher refuses a compile changing
# a file's mode or owner by path too (a seccomp filter), since Landlock does not fence that and the
# compile's account owns the folders of the work volume. Landlock needs no namespace and no change
# to the container's security profile, so the namespaces stay blocked as they are.
#
# The launcher is a small C program built here, static, in a stage of its own: the compiler stage
# receives the one file, and no C compiler ever reaches the image a survey runs in.
FROM ubuntu:26.04 AS launcher
RUN apt-get update \
    && apt-get install -y --no-install-recommends gcc libc6-dev linux-libc-dev \
    && rm -rf /var/lib/apt/lists/*
COPY native/compile-launch/compile-launch.c /src/
RUN gcc -std=c17 -O2 -static -Wall -Wextra -Werror -D_FORTIFY_SOURCE=2 -fstack-protector-strong \
        -o /silexgis-compile-launch /src/compile-launch.c \
    && /silexgis-compile-launch probe

FROM ubuntu:26.04 AS compiler
RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        aspnetcore-runtime-10.0 therion survex texlive-base texlive-metapost util-linux coreutils \
    && rm -rf /var/lib/apt/lists/* \
    && therion --version \
    && command -v cavern \
    && groupadd --gid 1654 therion \
    && useradd --uid 1654 --gid 1654 --no-create-home --shell /usr/sbin/nologin therion
COPY --from=launcher /silexgis-compile-launch /usr/local/bin/
# Last in this stage, after every package is installed: a hash of every installed package with its
# version. The service puts it into the fingerprint of the programs a compile runs, beside the
# version lines of Therion, Survex, pdfTeX and MetaPost, so an image rebuilt with other TeX
# packages, fonts or map projections — none of which changes a version line, and each of which can
# change an output — counts as another compiler, and nothing an earlier image compiled is reused.
RUN dpkg-query -W -f='${Package} ${Version}\n' | sha256sum | cut -d' ' -f1 > /etc/silexgis-compiler-packages

FROM compiler AS runtime
WORKDIR /app
COPY --from=build /app/publish .
# Runs are made under /work: a project sent as a tar in tar/, one directory per run, deleted when it
# ends; a project the application made in the volume both containers share in path/, compiled in
# place. The overlay mounts that volume here and in the application's container. The service's
# account has the uid and gid of the application's (1654), so each side can write and remove what
# the other made, and the directory must exist and belong to that account for a fresh volume to be
# seeded writable whichever container mounts it first.
# /data/compile-work is the same volume as a build worker's container of this image mounts it, beside
# a /work of its own; there too the folder has to belong to the account before the volume is made.
RUN mkdir -p /work /data/compile-work && chown 1654:1654 /work /data/compile-work
# The same program is also a build worker: started as `silexgis-worker` it serves nothing and calls an
# installation for steps to run. A worker is a second container of this image, beside the service,
# so that its token is never in the container a survey is compiled in.
RUN printf '%s\n' '#!/bin/sh' 'exec dotnet /app/SilexGis.TherionService.dll worker "$@"' > /usr/local/bin/silexgis-worker \
    && chmod 755 /usr/local/bin/silexgis-worker
USER therion
# The service is this container's only program, so whenever no compile is running every other
# process is one a compile left behind, and the service ends them all (never itself, never process
# 1). The overlay starts it under an init, which reaps what is ended; without one the ended
# processes stay as entries in the process table, no longer running.
ENV ASPNETCORE_HTTP_PORTS=3100 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    SILEXGIS__SurveyCompiler__WorkDir=/work \
    SILEXGIS__SurveyCompiler__AllowUnsandboxed=true \
    SILEXGIS__TherionService__EndLeftoverProcesses=true \
    SILEXGIS__TherionService__PathMode=true
EXPOSE 3100
ENTRYPOINT ["dotnet", "SilexGis.TherionService.dll"]
