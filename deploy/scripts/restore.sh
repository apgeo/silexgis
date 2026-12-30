#!/usr/bin/env sh
# Restore a SilexGIS backup produced by backup.sh into a running Docker Compose stack.
#
# Usage (from the deploy/ directory):
#   sh scripts/restore.sh ./backups/<timestamp>
#
# WARNING: this overwrites the current database and files volume (and, when the backup holds
# them, the browser-uploaded terrain rasters, the computed cave-potential maps and the git server's
# volume). Stop the api service first so nothing is writing during the restore:
#   docker compose stop api
#   sh scripts/restore.sh ./backups/<timestamp>
#   docker compose up -d
set -eu

SRC="${1:?usage: restore.sh <backup-dir>}"
SRC_ABS=$(cd "$SRC" && pwd)

fail() {
	echo "!! $*" >&2
	exit 1
}

[ -f "$SRC_ABS/db.sql.gz" ] || fail "missing $SRC_ABS/db.sql.gz"
[ -f "$SRC_ABS/files.tar.gz" ] || fail "missing $SRC_ABS/files.tar.gz"

# Everything below destroys what is there now, so every archive is read back in full first and a
# backup that cannot be restored whole is refused while the installation is still untouched. A copy
# cut short in transfer, or a dump that stopped halfway, would otherwise load as far as it goes with
# no error at all, after the schema and the uploads had already been removed.
echo "==> Checking $SRC_ABS before anything is changed"
gzip -t "$SRC_ABS/db.sql.gz" || fail "db.sql.gz does not decompress -- nothing was changed"
# pg_dump writes this line only after the last object, so a dump without it is incomplete.
gzip -dc "$SRC_ABS/db.sql.gz" | tail -n 20 | grep -q '^-- PostgreSQL database dump complete$' \
	|| fail "db.sql.gz is incomplete: it does not end with pg_dump's completion line -- nothing was changed"
tar -tzf "$SRC_ABS/files.tar.gz" > /dev/null || fail "files.tar.gz does not read back -- nothing was changed"
if [ -f "$SRC_ABS/terrain-uploads.tar.gz" ]; then
	tar -tzf "$SRC_ABS/terrain-uploads.tar.gz" > /dev/null \
		|| fail "terrain-uploads.tar.gz does not read back -- nothing was changed"
fi
if [ -f "$SRC_ABS/cave-potential.tar.gz" ]; then
	tar -tzf "$SRC_ABS/cave-potential.tar.gz" > /dev/null \
		|| fail "cave-potential.tar.gz does not read back -- nothing was changed"
fi
if [ -f "$SRC_ABS/git.tar.gz" ]; then
	tar -tzf "$SRC_ABS/git.tar.gz" > /dev/null \
		|| fail "git.tar.gz does not read back -- nothing was changed"
fi
# The volume name is <project>_<volume>, and the project is asked of the resolved compose
# config rather than assumed: on a host running more than one installation the projects differ
# by COMPOSE_PROJECT_NAME, and a restore that assumed the shipped name would erase the
# neighbouring installation's uploads. It is asked before anything is dropped, so a failure to
# answer stops the restore with the database as it was.
CONFIG=$(docker compose config --format json) || fail "could not read the compose configuration -- nothing was changed"
PROJECT=$(printf '%s' "$CONFIG" | python3 -c 'import json,sys; print(json.load(sys.stdin)["name"])') \
	|| fail "could not read the compose project name -- nothing was changed"
[ -n "$PROJECT" ] || fail "the compose configuration names no project -- nothing was changed"
GIT_SERVER=$(printf '%s' "$CONFIG" | python3 -c 'import json,sys; print("yes" if "git" in json.load(sys.stdin).get("services", {}) else "")') \
	|| fail "could not read the compose configuration's services -- nothing was changed"

# A database restored without the git server's volume of the same backup is older than the volume
# left running. The set of caves each hosted repository is held to lives only in the database, so
# the restored one has lost every cave a repository gained since, while the repository still holds
# those caves' surveys. The application holds a repository whose number on the git server is ahead
# of the database's -- it then only takes access away on it until an administrator releases it.
# Numbers begin with the first check of the git server by a version that keeps them: a backup older
# than that holds none, and every repository numbered since is held after it. A server never checked
# by such a version shows nothing. Rights narrowed since on the permission pages come back wider,
# which no number shows. So that
# is refused unless the operator says, knowing it, that the volume is to stay as it is.
if [ -n "$GIT_SERVER" ] && [ ! -f "$SRC_ABS/git.tar.gz" ] && [ "${SILEXGIS_RESTORE_KEEP_GIT:-}" != 1 ]; then
	fail "this backup holds no git.tar.gz, and the git server is in COMPOSE_FILE: its volume would stay newer than the restored database. A repository whose number on the git server is ahead of the backup's is held by the application until an administrator releases it, but a change that never reached the git server is not noticed, and rights narrowed since come back wider -- nothing was changed. Restore a backup that holds git.tar.gz, or run again with SILEXGIS_RESTORE_KEEP_GIT=1 once you have checked that no hosted repository gained a cave and nobody's rights on a hosted link were narrowed since this backup"
fi

echo "==> Restoring database from $SRC_ABS/db.sql.gz"
# Drop and recreate the public schema, then load the dump.
docker compose exec -T db psql -U silexgis -d silexgis \
	-c "DROP SCHEMA public CASCADE; CREATE SCHEMA public;"
# psql goes on past an error and still exits 0, so a restore that half failed used to end in
# "Done". Its errors are collected and judged here instead. Three are expected and harmless:
# the database image creates the geocoder's and topology's schemas itself, only `public` is
# dropped above, and the dump's CREATE SCHEMA for each of them then finds it already there.
#
# dash has no pipefail, so the decompressor's own status is written out from inside the pipeline
# and checked afterwards, as backup.sh does for pg_dump.
ERRORS=$(mktemp)
STATUS=$(mktemp)
trap 'rm -f "$ERRORS" "$STATUS"' EXIT
{
	unzipped=0
	gunzip -c "$SRC_ABS/db.sql.gz" || unzipped=$?
	echo "$unzipped" > "$STATUS"
} | docker compose exec -T db psql -U silexgis -d silexgis 2> "$ERRORS" || loaded=$?
cat "$ERRORS" >&2
if [ "$(cat "$STATUS")" != 0 ]; then
	echo "!! db.sql.gz stopped decompressing partway (exit $(cat "$STATUS")): the database holds only" >&2
	echo "!! part of the backup. The files volume has NOT been touched." >&2
	exit 1
fi
if [ "${loaded:-0}" != 0 ]; then
	echo "!! psql exited ${loaded} (it could not connect, or the connection was lost): the database is in" >&2
	echo "!! whatever state the load left it in; the files volume has NOT been touched." >&2
	exit 1
fi
UNEXPECTED=$(grep 'ERROR:' "$ERRORS" \
	| grep -Ev 'ERROR: +schema "(tiger|tiger_data|topology)" already exists' | wc -l | tr -d ' ')
if [ "$UNEXPECTED" -gt 0 ]; then
	echo "!! The database restore reported $UNEXPECTED error(s) -- see above. The database is in" >&2
	echo "!! whatever state the load left it in; the files volume has NOT been touched." >&2
	exit 1
fi

echo "==> Restoring files volume from $SRC_ABS/files.tar.gz"
# The api container runs as the image's non-root app user (uid and gid 1654 in the .NET runtime
# image), which must own the volume to write new uploads into it. A backup taken by the native
# installer records its own service account as the owner, and extracting that as root would hand
# every entry -- the volume's top folder included -- to a uid this container does not have. So
# ownership is not taken from the archive, and the whole tree is given to the app user afterwards.
docker run --rm \
	-v "${PROJECT}_silexgis-files":/data \
	-v "$SRC_ABS":/backup:ro \
	alpine sh -c 'rm -rf /data/* && tar xzf /backup/files.tar.gz --no-same-owner -C /data && chown -R 1654:1654 /data' \
	|| fail "the files volume could not be restored; the database has already been restored"

# Only present when the backup holds browser-uploaded rasters (and absent from backups made before
# they were archived), so its absence is not an error and leaves the terrain volume exactly as it is.
# The uploads folder alone is replaced; builds, pyramids and queued work beside it are not touched.
if [ -f "$SRC_ABS/terrain-uploads.tar.gz" ]; then
	echo "==> Restoring uploaded terrain rasters from $SRC_ABS/terrain-uploads.tar.gz"
	docker run --rm \
		-v "${PROJECT}_silexgis-terrain":/data \
		-v "$SRC_ABS":/backup:ro \
		alpine sh -c 'rm -rf /data/builds/uploads && mkdir -p /data/builds && tar xzf /backup/terrain-uploads.tar.gz --no-same-owner -C /data && chown 1654:1654 /data/builds && chown -R 1654:1654 /data/builds/uploads' \
		|| fail "the uploaded terrain rasters could not be restored; the database and files volume have already been restored"
else
	echo "==> No terrain-uploads.tar.gz in this backup -- the terrain volume is left as it is"
fi

# The same shape as the uploads above: present only when the backup holds computed cave-potential
# maps, and a backup made before they were archived leaves the folder as it is. Only that folder is
# replaced.
if [ -f "$SRC_ABS/cave-potential.tar.gz" ]; then
	echo "==> Restoring cave-potential maps from $SRC_ABS/cave-potential.tar.gz"
	docker run --rm \
		-v "${PROJECT}_silexgis-terrain":/data \
		-v "$SRC_ABS":/backup:ro \
		alpine sh -c 'rm -rf /data/builds/cave-potential && mkdir -p /data/builds && tar xzf /backup/cave-potential.tar.gz --no-same-owner -C /data && chown 1654:1654 /data/builds && chown -R 1654:1654 /data/builds/cave-potential' \
		|| fail "the cave-potential maps could not be restored; the database and files volume have already been restored"
else
	echo "==> No cave-potential.tar.gz in this backup -- the cave-potential maps are left as they are"
fi

# The git server's whole volume, put back while the server is stopped and before the application
# starts again, so the application's first look at it finds what the backup held. backup.sh copies
# the volume before it dumps the database, so the restored database is never the older of the two:
# the application's first check closes what the database does not know of -- repositories, accounts
# and tokens made after the copy -- and makes access what the database says, and the
# administration's git server page lists what it found. Should a repository's number on the git
# server still be ahead of the database's, that repository is held there instead: access to it is
# only taken away until an administrator releases it.
if [ -f "$SRC_ABS/git.tar.gz" ] && [ -n "$GIT_SERVER" ]; then
	echo "==> Restoring the git server from $SRC_ABS/git.tar.gz"
	docker compose stop git >/dev/null 2>&1 || true
	# The image runs as its own unprivileged user, uid and gid 1000, which must own what it reads.
	docker run --rm \
		-v "${PROJECT}_git-data":/data \
		-v "$SRC_ABS":/backup:ro \
		alpine sh -c 'find /data -mindepth 1 -maxdepth 1 -exec rm -rf {} + && tar xzf /backup/git.tar.gz --no-same-owner -C /data && chown -R 1000:1000 /data' \
		|| fail "the git server's volume could not be restored; the database and files volume have already been restored"
	echo "    the git server is stopped; docker compose up -d starts it with the rest"
	echo "    then open the administration's git server page, press Check now, and read what it found;"
	echo "    a repository marked Held has data newer than the database: look at it, then release it"
	echo "    if that page says the git server refused SilexGIS's own account -- the service password in"
	echo "    .env was changed after this backup was taken -- run scripts/git-server-init.sh again"
elif [ -f "$SRC_ABS/git.tar.gz" ]; then
	echo "==> git.tar.gz is in this backup, but the git server is not in COMPOSE_FILE -- it was not restored"
elif [ -n "$GIT_SERVER" ]; then
	echo "==> No git.tar.gz in this backup -- the git server's volume is left as it is (SILEXGIS_RESTORE_KEEP_GIT=1)"
	echo "    after docker compose up -d, open the administration's git server page and press Check now:"
	echo "    a repository whose number there is ahead of this backup's is marked Held and only loses access"
	echo "    until you release it (all of them, for a backup from before the numbers were kept);"
	echo "    rights narrowed since on the permission pages are as this backup has them"
fi

echo "==> Done. Start the stack: docker compose up -d"
echo "    (on another machine than the backup's: enter the mail password and the SMS gateway's"
echo "     credentials again under Administration > Installation settings, which says which are missing)"
