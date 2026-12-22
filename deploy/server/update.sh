#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Update a deployed SilexGIS to the latest commit on its tracked branch, keeping every byte
# of stored data, and put the previous version back if the new one does not come up healthy.
#
# What survives an update, and why: all persistent state lives in named Docker volumes
# (silexgis-db, silexgis-files, silexgis-keys, silexgis-terrain). Rebuilding images and
# recreating containers does not touch a volume. The one command that would destroy data is
# `docker compose down -v`; it appears nowhere in this script, and should appear nowhere in
# any procedure an operator runs against a live installation.
#
# Usage, as the deploy account:
#   silexgis-update            # update if the branch has moved
#   silexgis-update --check    # report whether it has, change nothing
#   silexgis-update --force    # rebuild and restart even at the same commit
#
# Overrides (environment):
#   SILEXGIS_APP_DIR        default /opt/silexgis
#   SILEXGIS_BACKUP_DIR     default /var/backups/silexgis
#   SILEXGIS_BACKUP_KEEP    default 10     how many timestamped backups to retain
#   SILEXGIS_HEALTH_TIMEOUT default 300    seconds to wait for /health/ready
#   SILEXGIS_SKIP_BACKUP    default 0      set 1 to skip the pre-update backup (discouraged)
#   SILEXGIS_UPDATE_LOCK    default /tmp/silexgis-update.lock   shared with reset.sh
#
# What "up to date" compares: the commit last deployed -- recorded only once a version has answered
# healthy -- against the branch, never the checkout's HEAD against it. The checkout is
# fast-forwarded before the build, so after an update cut short (an SSH session dropped mid-build,
# a host shutdown, a failed submodule update) HEAD already equals the branch while the previous
# build is still what runs; comparing HEAD made every later run say "already up to date" and the
# new code never deployed. An installation that has no record yet counts its HEAD as deployed.
#
# Exit status: 0 only when the new version was built, started and answered healthy. Any other
# outcome exits 1 with a FAILED line saying what failed, whether the previous version is running
# again, and whether the database may already have been migrated.
set -euo pipefail

# ---------------------------------------------------------------------------
# Run from a copy of ourselves. This script lives inside the checkout it is about to `git
# pull`, and bash reads a script incrementally as it executes: replacing the file underneath a
# running shell can make it resume at a byte offset that is now the middle of a different
# line. Copying to a temporary file and re-execing once removes the whole class of problem.
# Where the script was started from is remembered first, because after the re-exec $0 names the
# temporary copy: a successful update refreshes that original from the checkout (see the end).
# ---------------------------------------------------------------------------
if [ "${SILEXGIS_UPDATE_REEXEC:-}" != 1 ]; then
	_self="$(mktemp /tmp/silexgis-update.XXXXXX.sh)"
	cp "$0" "$_self"
	chmod +x "$_self"
	export SILEXGIS_UPDATE_REEXEC=1
	export SILEXGIS_UPDATE_SELFCOPY="$_self"
	SILEXGIS_UPDATE_ORIGINAL="$(readlink -f "$0" 2>/dev/null || printf '%s' "$0")"
	export SILEXGIS_UPDATE_ORIGINAL
	exec "$_self" "$@"
fi
trap '[ -n "${SILEXGIS_UPDATE_SELFCOPY:-}" ] && rm -f "$SILEXGIS_UPDATE_SELFCOPY"' EXIT

APP_DIR="${SILEXGIS_APP_DIR:-/opt/silexgis}"
DEPLOY_DIR="$APP_DIR/deploy"
BACKUP_DIR="${SILEXGIS_BACKUP_DIR:-/var/backups/silexgis}"
BACKUP_KEEP="${SILEXGIS_BACKUP_KEEP:-10}"
HEALTH_TIMEOUT="${SILEXGIS_HEALTH_TIMEOUT:-300}"
SKIP_BACKUP="${SILEXGIS_SKIP_BACKUP:-0}"

MODE=update
case "${1:-}" in
	--check) MODE=check ;;
	--force) MODE=force ;;
	"") ;;
	*) echo "unknown argument: $1" >&2; exit 2 ;;
esac

say()  { printf '\n==> %s\n' "$*"; }
fail() { printf '\nFAILED: %s\n' "$*" >&2; exit 1; }

[ -d "$APP_DIR/.git" ] || fail "$APP_DIR is not a git checkout"
cd "$DEPLOY_DIR"
[ -f .env ] || fail "$DEPLOY_DIR/.env is missing"

# ---------------------------------------------------------------------------
# The survey compiler refuses to start without the secret it shares with the application, and an
# installation made before the installer wrote one has none: its first update with the compiler's
# overlay in use would build everything and then fail on that line. Where the overlay is in use and
# .env has no secret, one is made and appended before anything else, and never printed. --check
# changes nothing, so it only says that the next update will.
# ---------------------------------------------------------------------------
if grep -Eq '^(COMPOSE_FILE=.*docker-compose\.therion\.yml|SILEXGIS__SurveyCompiler__Mode=service[[:space:]]*$)' .env \
	&& ! grep -Eq '^SILEXGIS__SurveyCompiler__ServiceSecret=[^[:space:]]' .env; then
	if [ "$MODE" = check ]; then
		echo "note: the survey compiler's overlay is in use and .env has no SILEXGIS__SurveyCompiler__ServiceSecret; the next update adds one"
	else
		_secret="$(openssl rand -hex 32)" || fail "could not make a secret for the survey compiler (openssl rand failed)"
		[ "${#_secret}" -eq 64 ] || fail "could not make a secret for the survey compiler (openssl rand gave no 64-digit value)"
		# A file that ends without a line break would join the new line to its last one.
		[ -z "$(tail -c 1 .env)" ] || printf '\n' >> .env
		{
			echo
			echo "# Shared by the application and the survey compiler (docker-compose.therion.yml), which"
			echo "# refuses to start without it. Added by the update of $(date -u +%Y-%m-%d)."
			echo "SILEXGIS__SurveyCompiler__ServiceSecret=$_secret"
		} >> .env
		unset _secret
		say "Added a shared secret for the survey compiler to $DEPLOY_DIR/.env (SILEXGIS__SurveyCompiler__ServiceSecret); its value is not shown"
	fi
fi

# Check the address users actually reach, and follow redirects to it. Checking
# http://127.0.0.1:<port> instead looks equivalent and is not: with the TLS overlay in front,
# that port belongs to Caddy, which answers every plain-HTTP request with a 308 to https --
# and curl treats a 308 as success, so the gate would go green without one byte having come
# from the API. Asserting the body rather than the status closes the same gap from the other
# side: a proxy error page is a 200 as far as an exit code is concerned.
PUBLIC_URL="$(sed -n 's#^SILEXGIS_PUBLIC_URL=##p' .env | tail -1)"
if [ -z "$PUBLIC_URL" ]; then
	HTTP_PORT="$(sed -n 's/^SILEXGIS_HTTP_PORT=//p' .env | tail -1)"
	PUBLIC_URL="http://127.0.0.1:${HTTP_PORT:-8080}"
fi
HEALTH_URL="${PUBLIC_URL%/}/health/ready"

# One updater at a time. Two concurrent builds on a small host is how an update runs the
# machine out of memory and leaves neither version running.
exec 9>"${SILEXGIS_UPDATE_LOCK:-/tmp/silexgis-update.lock}"
flock -n 9 || fail "another update is already running"

# A signal (a dropped SSH session, a shutdown) ends the run with a FAILED line rather than silently.
# Nothing is rolled back here: a rollback is a rebuild, too long to start from a signal handler, and
# the deployed-commit record below makes the next run finish the update instead.
trap 'fail "interrupted by SIGHUP -- the previous version is still running; run the update again to finish it"' HUP
trap 'fail "interrupted by SIGINT -- the previous version is still running; run the update again to finish it"' INT
trap 'fail "interrupted by SIGTERM -- the previous version is still running; run the update again to finish it"' TERM

BRANCH="$(git -C "$APP_DIR" rev-parse --abbrev-ref HEAD)"
git -C "$APP_DIR" fetch --quiet origin "$BRANCH"
DEPLOYED_RECORD="$(git -C "$APP_DIR" rev-parse --path-format=absolute --git-path silexgis-deployed-commit)"
CURRENT=""
if [ -s "$DEPLOYED_RECORD" ]; then
	CURRENT="$(head -n 1 "$DEPLOYED_RECORD")"
	if ! git -C "$APP_DIR" cat-file -e "${CURRENT}^{commit}" 2>/dev/null; then
		echo "warning: the recorded deployed commit $CURRENT is not in this checkout; using HEAD" >&2
		CURRENT=""
	fi
fi
[ -n "$CURRENT" ] || CURRENT="$(git -C "$APP_DIR" rev-parse HEAD)"
TARGET="$(git -C "$APP_DIR" rev-parse "origin/$BRANCH")"

echo "branch:  $BRANCH"
echo "current: $(git -C "$APP_DIR" rev-parse --short "$CURRENT")"
echo "target:  $(git -C "$APP_DIR" rev-parse --short "$TARGET")"

# ---------------------------------------------------------------------------
# The installation's own git server (docker-compose.git.yml in COMPOSE_FILE) runs the version that
# file pins, unless .env pins one itself. Forgejo migrates its own database when it starts and will
# not start on a database a later version has migrated, so an update that moves the pin is the one
# change here that rolling the code back does not undo: the way back is the backup this update
# takes. It is said before anything is done, and by --check. Across a major version the server's
# queues are emptied after the backup and before the new version starts, as Forgejo's upgrade notes
# ask; between patch versions there is nothing to do.
# ---------------------------------------------------------------------------
git_server_tag_at() {
	git -C "$APP_DIR" show "$1:deploy/docker-compose.git.yml" 2>/dev/null \
		| sed -n 's/^[[:space:]]*image:[[:space:]]*//p' | head -n 1 \
		| sed 's/.*\${SILEXGIS_GIT_IMAGE_TAG:-\([^}]*\)}.*/\1/'
}
GIT_FROM=""; GIT_TO=""; GIT_MAJOR=""
if grep -Eq '^COMPOSE_FILE=.*docker-compose\.git\.yml' .env && ! grep -Eq '^SILEXGIS_GIT_IMAGE_TAG=[^[:space:]]' .env; then
	GIT_FROM="$(git_server_tag_at "$CURRENT")"
	GIT_TO="$(git_server_tag_at "$TARGET")"
	if [ -n "$GIT_FROM" ] && [ -n "$GIT_TO" ] && [ "$GIT_FROM" != "$GIT_TO" ]; then
		[ "${GIT_FROM%%.*}" = "${GIT_TO%%.*}" ] || GIT_MAJOR=1
		echo "git server: $GIT_FROM -> $GIT_TO${GIT_MAJOR:+ (a new major version)}"
		echo "    it migrates its own database when it starts and cannot go back to $GIT_FROM;"
		echo "    after this update the way back is restoring the backup it takes first"
	else
		GIT_FROM=""
	fi
fi

if [ "$MODE" = check ]; then
	if [ "$CURRENT" = "$TARGET" ]; then
		echo "up to date"
	else
		echo
		echo "$(git -C "$APP_DIR" rev-list --count "$CURRENT..$TARGET") commit(s) available:"
		git -C "$APP_DIR" log --oneline --no-decorate "$CURRENT..$TARGET" | sed 's/^/    /'
	fi
	exit 0
fi

if [ "$CURRENT" = "$TARGET" ] && [ "$MODE" != force ]; then
	echo
	echo "already up to date -- nothing to do (use --force to rebuild anyway)"
	exit 0
fi

# ---------------------------------------------------------------------------
# Back up before anything can change the schema. Migrations run when the API container
# starts, so by the time a bad migration is visible it has already been attempted; the backup
# taken here is what makes that recoverable rather than merely observable.
# ---------------------------------------------------------------------------
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
# What a failure message tells the operator to restore from, if anything.
BACKUP_NOTE="no backup was taken by this update (SILEXGIS_SKIP_BACKUP=1)"
if [ "$SKIP_BACKUP" != 1 ]; then
	say "Backup -> $BACKUP_DIR/$STAMP"
	mkdir -p "$BACKUP_DIR/$STAMP"
	# A compose that cannot run at all is not "no database yet": read as that, it skipped the
	# backup and updated anyway.
	running="$(docker compose ps --status running --services)" || \
		fail "docker compose could not list the services (its error is above) -- refusing to update without a backup"
	# A stopped db container is not an empty database either: the volume still holds every row,
	# and the new API would migrate it the moment the stack comes up. So start the database on
	# its own, wait for its health check, and back it up like any other. On an installation that
	# has never held data this dumps an empty schema, which costs nothing.
	if ! printf '%s\n' "$running" | grep -qx db; then
		echo "    database is not running; starting it to take the backup"
		docker compose up -d --wait db || \
			fail "could not start the database to back it up (its error is above) -- refusing to update without a backup"
	fi
	sh scripts/backup.sh "$BACKUP_DIR/$STAMP" || fail "backup failed -- refusing to update"
	echo "$CURRENT" > "$BACKUP_DIR/$STAMP/commit.txt"
	BACKUP_NOTE="restore the backup at $BACKUP_DIR/$STAMP with deploy/scripts/restore.sh"
else
	say "Backup skipped (SILEXGIS_SKIP_BACKUP=1)"
fi
if [ -n "$GIT_FROM" ]; then
	BACKUP_NOTE="$BACKUP_NOTE (the git server too: if $GIT_TO has started, $GIT_FROM will not start on what it migrated)"
	if [ -n "$GIT_MAJOR" ]; then
		say "Emptying the git server's queues before $GIT_TO starts"
		docker compose exec -T git forgejo manager flush-queues </dev/null \
			|| echo "    warning: the git server's queues could not be emptied (is it running?); its new version takes over what is left"
	fi
fi

# Written down before HEAD moves: an installation updated before the record existed has none (what
# it runs is what its HEAD says), and a run cut short after the fast-forward must still leave the
# previous version named as the one deployed.
echo "$CURRENT" > "$DEPLOYED_RECORD"

say "Updating checkout to $(git -C "$APP_DIR" rev-parse --short "$TARGET")"
git -C "$APP_DIR" merge --ff-only "origin/$BRANCH" || \
	fail "cannot fast-forward -- the checkout has diverged from origin/$BRANCH"

# A fast-forward moves the submodule *pointer* without touching the submodule's working tree.
# Skipping this builds new application code against the old survey readers, which either fails
# to compile or -- worse -- succeeds against the wrong version.
SUBMODULES_UPDATED=1
git -C "$APP_DIR" submodule update --init --recursive --quiet || SUBMODULES_UPDATED=0

# Every step below is a single command tested on its own. They used to be two commands inside a
# function called as an `if` condition -- and bash ignores `set -e` for everything inside such a
# function, so a failed build fell through to `up -d`, which restarted the previous images, the
# previous API answered healthy, and the script reported "Updated" with exit 0.

# Polls until the public health address answers healthy or the timeout has passed. It always
# probes at least once, so a timeout of 0 means "check once, now".
wait_healthy() {
	local deadline=$(( SECONDS + HEALTH_TIMEOUT ))
	while :; do
		if curl -fsSL --max-time 10 "$HEALTH_URL" 2>/dev/null | grep -qi healthy; then return 0; fi
		[ "$SECONDS" -lt "$deadline" ] || return 1
		sleep 5
	done
}

# Puts the previous commit back and brings its containers up. Each command is checked explicitly
# because this runs as a condition, where `set -e` does not apply. The rebuild is without --pull:
# the previous version's base images are in the local cache, and a registry that cannot be
# reached may be the very reason the update failed. Rebuilding is needed even when the update
# failed at the build: a build that got halfway has already re-pointed some image tags at the new
# code, and the next `up` would start those.
roll_back() {
	git -C "$APP_DIR" reset --hard --quiet "$CURRENT" || return 1
	git -C "$APP_DIR" submodule update --init --recursive --quiet || return 1
	docker compose build || return 1
	docker compose up -d --remove-orphans || return 1
}

# Rolls back after a failed step and exits 1, saying what failed and what is running now.
#   $1  what failed, as a sentence start ("the new version did not build")
#   $2  "migrated" if the new API may have started and so may have applied migrations
abort_update() {
	local what="$1" migrated="${2:-}" previous
	previous="$(git -C "$APP_DIR" rev-parse --short "$CURRENT")"
	say "Update failed: $what -- rolling back to $previous"
	local schema="No new container was started, so the database is as it was."
	if [ "$migrated" = migrated ]; then
		docker compose logs --tail 60 api || true
		schema="If the new version had already applied a database migration, restoring the code is not enough:
$BACKUP_NOTE."
	fi
	if ! roll_back; then
		fail "$what, AND the previous version could not be put back (the error is above).
Check \`docker compose ps\` in $DEPLOY_DIR; $BACKUP_NOTE."
	fi
	say "Waiting for $HEALTH_URL (previous version)"
	if ! wait_healthy; then
		fail "$what, AND the previous version did not come back up within ${HEALTH_TIMEOUT}s.
$BACKUP_NOTE."
	fi
	fail "$what; the previous version ($previous) is running again.
$schema"
}

[ "$SUBMODULES_UPDATED" = 1 ] || abort_update "the submodules could not be updated (the error is above)"

say "Build"
docker compose build --pull || abort_update "the new version did not build (the error is above)"

say "Start"
docker compose up -d --remove-orphans || \
	abort_update "the new version did not start (the error is above; a failing database migration shows up here)" migrated

say "Waiting for $HEALTH_URL"
wait_healthy || abort_update "the new version did not become healthy within ${HEALTH_TIMEOUT}s" migrated
say "Healthy at $(git -C "$APP_DIR" rev-parse --short HEAD)"
git -C "$APP_DIR" rev-parse HEAD > "$DEPLOYED_RECORD"

say "Housekeeping"
docker image prune -f >/dev/null || true
# Build cache is the one thing here that grows without bound: every update leaves a new set of
# layers behind, and on a single-disk host that is what eventually fills it. Two weeks keeps
# the cache that makes an incremental rebuild fast while bounding the total.
docker builder prune -f --filter until=336h >/dev/null || true
if [ -d "$BACKUP_DIR" ]; then
	# shellcheck disable=SC2012
	ls -1dt "$BACKUP_DIR"/*/ 2>/dev/null | tail -n "+$((BACKUP_KEEP + 1))" | while read -r old; do
		echo "    removing old backup $(basename "$old")"
		rm -rf "$old"
	done
fi
df -h / | tail -1 | sed 's/^/    disk: /'

say "Updated $(git -C "$APP_DIR" rev-parse --short "$CURRENT") -> $(git -C "$APP_DIR" rev-parse --short HEAD)"

# The update runs from a copy installed outside the checkout (the silexgis-update wrapper's), which
# nothing else refreshes, so a fix to this script would reach the host only when an operator re-ran
# the installer. Now that the new version is deployed, the checkout's copy replaces the installed
# one -- written beside it and renamed over it, so a run starting at that moment reads one whole
# file or the other. A run from the checkout's own copy has nothing to refresh.
CHECKOUT_COPY="$(readlink -f "$APP_DIR/deploy/server/update.sh" 2>/dev/null || true)"
INSTALLED_COPY="${SILEXGIS_UPDATE_ORIGINAL:-}"
if [ -n "$INSTALLED_COPY" ] && [ -f "$CHECKOUT_COPY" ] && [ "$INSTALLED_COPY" != "$CHECKOUT_COPY" ] \
	&& ! cmp -s "$CHECKOUT_COPY" "$INSTALLED_COPY"; then
	staged="$INSTALLED_COPY.new.$$"
	if cp "$CHECKOUT_COPY" "$staged" && chmod 755 "$staged" && mv -f "$staged" "$INSTALLED_COPY"; then
		echo "    refreshed $INSTALLED_COPY from the checkout"
	else
		rm -f "$staged"
		echo "warning: could not refresh $INSTALLED_COPY from the checkout; re-run deploy/server/install-ops.sh" >&2
	fi
fi
