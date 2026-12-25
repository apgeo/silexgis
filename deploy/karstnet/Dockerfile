# SPDX-License-Identifier: AGPL-3.0-or-later
#
# The karstnet worker image: the karstnet library and the loop that runs it over the passage
# networks the application hands over (docker-compose.karstnet.yml).
#
# The base image is pinned by digest and every package by requirements.txt, installed without
# letting pip resolve anything: a figure that quietly changes with a transitive upgrade is the
# failure this prevents. The developer's reference values (scripts/karstnet-oracle.mjs) are computed
# with the same base, the same pins and the same figures module, so what the tests prove is what runs.
FROM python:3.11-slim@sha256:9534e5a8e315485d4061ed659af0fd78a284c015f9b73661b41d6bab25604534

COPY requirements.txt /opt/worker/requirements.txt
RUN pip install --no-cache-dir --no-deps -r /opt/worker/requirements.txt

# The application and this worker write into the same volume, one after the other, so both run as
# the same user: 1654 is the id the application's own image gives its unprivileged user.
ARG APP_UID=1654
RUN groupadd --gid ${APP_UID} worker \
    && useradd --uid ${APP_UID} --gid ${APP_UID} --no-create-home --shell /usr/sbin/nologin worker

COPY karst_figures.py karst_analyses.py /opt/worker/
COPY karstnet-worker.py /usr/local/bin/karstnet-worker
RUN chmod 0755 /usr/local/bin/karstnet-worker && python -m compileall -q /opt/worker

# The mount point must exist in the image and belong to that user before privileges are dropped:
# Docker seeds a fresh named volume from it, ownership included.
RUN mkdir -p /data/karstnet/jobs && chown -R ${APP_UID}:${APP_UID} /data/karstnet
USER ${APP_UID}:${APP_UID}

ARG WORKER_VERSION=1
# Matplotlib is loaded by karstnet at import and draws nothing here; it wants a cache directory, and
# the filesystem is read-only but for /tmp.
ENV SILEXGIS_KARSTNET_ROOT=/data/karstnet \
    SILEXGIS_KARSTNET_WORKER_VERSION=${WORKER_VERSION} \
    PYTHONUNBUFFERED=1 \
    HOME=/tmp MPLBACKEND=Agg MPLCONFIGDIR=/tmp/matplotlib
WORKDIR /data/karstnet
# -I: the worker ignores PYTHONPATH and the current directory, so nothing dropped into a job
# directory can be imported by it.
ENTRYPOINT ["python3", "-I", "/usr/local/bin/karstnet-worker"]
