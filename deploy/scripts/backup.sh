#!/usr/bin/env sh
# Back up the SilexGIS database and uploaded files from a running Docker Compose stack.
#
# Usage (from the deploy/ directory):
#   sh scripts/backup.sh            # → ./backups/<UTC timestamp>/
#   sh scripts/backup.sh /path/out  # → /path/out/
#
# Produces db.sql.gz (pg_dump), files.tar.gz (the uploads volume) and, when anybody has uploaded
# terrain rasters through the browser, terrain-uploads.tar.gz (those rasters only), when any
# cave-potential map has been computed, cave-potential.tar.gz (those maps only) and, when the
# installation's own git server is in use (docker-compose.git.yml in COMPOSE_FILE), git.tar.gz (its
# whole volume, copied while it is stopped). Restore with restore.sh.
#
# Either every archive is written and checked, or none is: the archives are written into a hidden
# staging folder and moved beside it only once all of them are complete, and any failure removes
# the staging folder (and the output folder, if that leaves it empty) and exits non-zero. A caller
# -- the updater before it migrates, the reset before it restores, the nightly unit before it
# prunes older backups -- may therefore take exit 0 to mean "a restorable backup is here".
#
# This stays POSIX sh, because every caller and the documented cron line start it as `sh ...`, and
# /bin/sh is dash on Debian and Ubuntu.
set -eu

STAMP=$(date -u +%Y%m%dT%H%M%SZ)
OUT="${1:-./backups/$STAMP}"
mkdir -p "$OUT"
OUT_ABS=$(cd "$OUT" && pwd)
STAGE="$OUT_ABS/.incomplete"
rm -rf "$STAGE"
mkdir "$STAGE"

complete=
git_stopped=
cleanup() {
	# The git server is stopped only while its volume is copied; whatever ends the script, it is
	# started again. One trap holds both, because a second `trap ... EXIT` would replace this one.
	if [ -n "$git_stopped" ]; then
		docker compose start git >/dev/null 2>&1 \
			|| echo "the git server could not be started again: docker compose start git" >&2
		git_stopped=
	fi
	[ -n "$complete" ] && return 0
	rm -rf "$STAGE"
	rmdir "$OUT_ABS" 2>/dev/null || true
	echo "FAILED: no backup was written to $OUT_ABS" >&2
}
trap cleanup EXIT
# dash runs the EXIT trap only on an exit, not on a signal: turn the signals into exits.
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM

fail() {
	echo "FAILED: $*" >&2
	exit 1
}

# Every volume is named <project>_<volume>, and the project is asked of the resolved
# compose config rather than assumed: the files ship with `name: silexgis`, but a host running
# more than one installation distinguishes them with COMPOSE_PROJECT_NAME, and a backup that
# assumed the shipped name would silently dump the neighbouring installation's uploads.
CONFIG=$(docker compose config --format json) || fail "could not read the compose configuration"
PROJECT=$(printf '%s' "$CONFIG" | python3 -c 'import json,sys; print(json.load(sys.stdin)["name"])') \
	|| fail "could not read the compose project name"
[ -n "$PROJECT" ] || fail "the compose configuration names no project"
GIT_SERVER=$(printf '%s' "$CONFIG" | python3 -c 'import json,sys; print("yes" if "git" in json.load(sys.stdin).get("services", {}) else "")') \
	|| fail "could not read the compose configuration's services"

# The installation's own git server: its one volume holds the repositories, its database, its
# configuration and the secrets it made for itself, and a copy of a stopped server is consistent
# and restores in one step. So it is stopped for the length of the copy -- pushes and the
# application's polls fail meanwhile and are tried again -- and started again straight after, or by
# the trap above if anything fails. A git server that was not running is copied as it is.
#
# It is copied before the database is dumped, never after. The set of caves each hosted repository
# is held to lives only in the database: a dump older than the volume has lost the caves a
# repository gained in between, while the repository still holds their surveys, and the
# application's first check after a restore would let in readers who cannot place them. A dump
# newer than the volume is the safe way round -- the application closes what it does not know of.
# A bundle export sets SILEXGIS_BACKUP_SKIP_GIT=1: a bundle never carries the volume.
if [ -n "$GIT_SERVER" ] && [ "${SILEXGIS_BACKUP_SKIP_GIT:-}" != 1 ]; then
	echo "==> Git server -> $OUT/git.tar.gz (stopped while it is copied)"
	if docker compose ps --status running --services 2>/dev/null | grep -qx git; then
		git_stopped=1
		docker compose stop git >/dev/null || fail "could not stop the git server"
	fi
	docker run --rm \
		-v "${PROJECT}_git-data":/data:ro \
		-v "$STAGE":/backup \
		alpine tar czf /backup/git.tar.gz -C /data . \
		|| fail "could not archive the git server's volume"
	if [ -n "$git_stopped" ]; then
		docker compose start git >/dev/null || fail "the git server could not be started again: docker compose start git"
		git_stopped=
	fi
	gzip -t "$STAGE/git.tar.gz" || fail "the git server's archive does not read back"
fi

echo "==> Database  -> $OUT/db.sql.gz"
# dash has no pipefail: the status of `pg_dump | gzip` is gzip's alone, and a dump that failed
# halfway would be compressed into a small, valid archive. So the dump's own status is written out
# from inside the pipeline and checked afterwards, and the archive is then read back in full: it
# must decompress cleanly and end with the completion line pg_dump writes only after the last
# object (a stream cut off early has no such line, whatever status was reported for it). The dump
# is compressed as it streams rather than first written out plain, so a backup never needs room
# for an uncompressed copy of the database.
{
	status=0
	docker compose exec -T db pg_dump -U silexgis -d silexgis || status=$?
	echo "$status" > "$STAGE/pg_dump.status"
} | gzip > "$STAGE/db.sql.gz" || fail "could not compress the database dump"
status=$(cat "$STAGE/pg_dump.status" 2>/dev/null || echo unknown)
[ "$status" = 0 ] || fail "pg_dump failed (exit $status) -- the database was not backed up"
rm -f "$STAGE/pg_dump.status"
gzip -t "$STAGE/db.sql.gz" || fail "the compressed database dump does not read back"
gzip -dc "$STAGE/db.sql.gz" | tail -n 20 | grep -q '^-- PostgreSQL database dump complete$' \
	|| fail "the database dump is incomplete: it does not end with pg_dump's completion line"

# The files volume is dumped via a throwaway container so we do not depend on the api
# container being up.
echo "==> Files     -> $OUT/files.tar.gz"
docker run --rm \
	-v "${PROJECT}_silexgis-files":/data:ro \
	-v "$STAGE":/backup \
	alpine tar czf /backup/files.tar.gz -C /data . \
	|| fail "could not archive the files volume"
gzip -t "$STAGE/files.tar.gz" || fail "the files archive does not read back"


# Rasters uploaded through the browser exist nowhere else: a build copies the ones it names into its
# own folder, but the originals stay in the uploads folder of the terrain volume and the copies go
# when a build is deleted. Everything else on that volume -- downloaded elevation, reprojected
# copies, tiles, published pyramids -- is derived data that a new build recreates, and is the
# volume's bulk (tens of gigabytes), so only the uploads folder is archived. An installation that
# never uploaded a raster has nothing to archive, and gets no file rather than an empty one.
echo "==> Terrain   -> $OUT/terrain-uploads.tar.gz (browser-uploaded rasters only)"
docker run --rm \
	-v "${PROJECT}_silexgis-terrain":/data:ro \
	-v "$STAGE":/backup \
	alpine sh -c 'if [ -d /data/builds/uploads ] && [ -n "$(ls -A /data/builds/uploads)" ]; then tar czf /backup/terrain-uploads.tar.gz -C /data builds/uploads; else echo "    no uploaded rasters -- nothing to archive"; fi' \
	|| fail "could not archive the uploaded terrain rasters"
if [ -f "$STAGE/terrain-uploads.tar.gz" ]; then
	gzip -t "$STAGE/terrain-uploads.tar.gz" || fail "the terrain archive does not read back"
fi

# A cave-potential map is dated and kept on purpose: it records what the evidence came to on the day
# it was computed, and cannot be recomputed from today's elevation and today's features to give the
# same answer. Its row lives in the database, which this backup restores, so without the file a
# restored installation would list maps nobody can open. Only that folder is archived, for the same
# reason as above: the rest of the terrain volume is derived. An installation that never ran a model
# has nothing to archive, and gets no file.
echo "==> Potential -> $OUT/cave-potential.tar.gz (computed cave-potential maps only)"
docker run --rm \
	-v "${PROJECT}_silexgis-terrain":/data:ro \
	-v "$STAGE":/backup \
	alpine sh -c 'if [ -d /data/builds/cave-potential ] && [ -n "$(ls -A /data/builds/cave-potential)" ]; then tar czf /backup/cave-potential.tar.gz -C /data builds/cave-potential; else echo "    no cave-potential maps -- nothing to archive"; fi' \
	|| fail "could not archive the cave-potential maps"
if [ -f "$STAGE/cave-potential.tar.gz" ]; then
	gzip -t "$STAGE/cave-potential.tar.gz" || fail "the cave-potential archive does not read back"
fi

# Everything is complete: move it into place. The database dump goes last, so that an output
# folder holding a db.sql.gz from this run also holds the rest of it.
for name in files.tar.gz terrain-uploads.tar.gz cave-potential.tar.gz git.tar.gz db.sql.gz; do
	if [ -f "$STAGE/$name" ]; then
		mv -f "$STAGE/$name" "$OUT_ABS/$name" || fail "could not move $name into $OUT_ABS"
	fi
done
rmdir "$STAGE" || fail "unexpected files left in $STAGE"
complete=1

echo "==> Done: $OUT_ABS"
# Said, never copied: the file holds passwords in the clear, and a backup is the copy most likely to
# travel. Whoever restores on another machine finds out there that it was needed.
echo "==> Keep a copy of the settings file yourself, somewhere safe and off this machine:"
echo "      $(pwd)/.env"
echo "    It is NOT in this backup, because it holds passwords in the clear -- the database's among"
echo "    them. It also says which parts of the installation run (COMPOSE_FILE) and how. Copy it again"
echo "    whenever it changes, and any compose file of your own with it. See 'Restoring on a new"
echo "    machine' in docs/INSTALL.md."
echo "    (data-protection keys and token certificates are NOT backed up; losing them invalidates"
echo "     outstanding file links and sessions, and makes the mail password, the SMS gateway's"
echo "     credentials, repository access tokens, webhook signing secrets and the shown addresses of"
echo "     public shares unreadable until they are set again; no other stored data is lost. See"
echo "     'What the data-protection keys hold' in docs/INSTALL.md.)"
echo "    (baked terrain is NOT backed up beyond the rasters uploaded through the browser and the"
echo "     computed cave-potential maps: the"
echo "     rest is derived data whose recipe is in the database, it is the largest and least"
echo "     valuable thing on disk, and losing it costs the 3D view its ground until a build is"
echo "     run again. See 'Backups' in docs/INSTALL.md. Photo libraries have their own state"
echo "     and are not covered either.)"
