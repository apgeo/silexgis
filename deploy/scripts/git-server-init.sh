#!/usr/bin/env sh
# Set up the installation's own git server, or give its administrator account a new password.
#
# Usage (from the deploy/ directory):
#   sh scripts/git-server-init.sh --public-url https://git.caves.example.org
#   sh scripts/git-server-init.sh --tls git.caves.example.org    # a site of its own through the TLS overlay
#   sh scripts/git-server-init.sh --port --public-url https://git.caves.example.org
#                                                                # a port on 127.0.0.1 for a proxy of your own
#   sh scripts/git-server-init.sh                                # again later: a new password, nothing else changed
#   sh scripts/git-server-init.sh --adopt                        # this server is the installation's own (see below)
#
# What it does, each step only where it is still needed:
#   1. adds docker-compose.git.yml (and the TLS or port overlay asked for) to COMPOSE_FILE in .env,
#      and writes SILEXGIS_GIT_PUBLIC_URL (and SILEXGIS_GIT_DOMAIN) there;
#   2. makes the git server's own secret key before its first start -- the image writes an empty
#      one, and the server then runs on a key every copy of it shares -- and never changes a key
#      that is already there;
#   3. starts the git server and waits until it answers;
#   4. makes the application's account on it, an administrator, if it is not there yet;
#   5. gives that account a new password, made here and never shown, and writes it into .env as
#      SILEXGIS_GIT_SERVICE_PASSWORD, with .env kept at mode 600;
#   6. restarts the stack if it is running, so the application reads the new password.
# Run again, it changes the password and nothing else: that is how the password is changed, and how
# an installation whose .env lost it gets one again.
#
# The password never appears on a command line, here or inside the container: it is made here, and
# reaches the git server in a request whose details curl reads from its standard input, signed in
# with a token made for that one request and deleted straight after.
#
# --adopt: the application refuses, at its first start, a git server that already holds accounts or
# repositories it has no record of, and changes nothing there -- because it closes everything on its
# git server that it did not make, which on a server something else uses is everything. After a
# restore that brought back the application's database from before its git server was first taken
# over, with the git server's data from after, that refusal is wrong. --adopt is the operator saying
# so: it asks twice, then records in the application's database that this git server is its own.
# The application must have started once with the git server switched on (its tables exist).
#
# POSIX sh, as the scripts beside it are.
set -eu

ENV_FILE=.env
OVERLAY=docker-compose.git.yml
TLS_OVERLAY=docker-compose.git-tls.yml
PORT_OVERLAY=docker-compose.git-port.yml

fail() {
	echo "FAILED: $*" >&2
	exit 1
}

usage() {
	sed -n '2,12p' "$0" | sed 's/^# \{0,1\}//'
	exit "${1:-0}"
}

PUBLIC_URL=
TLS_DOMAIN=
WITH_PORT=
ADOPT=
while [ $# -gt 0 ]; do
	case "$1" in
	--public-url) [ $# -ge 2 ] || usage 2; PUBLIC_URL=$2; shift 2 ;;
	--public-url=*) PUBLIC_URL=${1#*=}; shift ;;
	--tls) [ $# -ge 2 ] || usage 2; TLS_DOMAIN=$2; shift 2 ;;
	--tls=*) TLS_DOMAIN=${1#*=}; shift ;;
	--port) WITH_PORT=1; shift ;;
	--adopt) ADOPT=1; shift ;;
	-h | --help) usage 0 ;;
	*) echo "unknown argument: $1" >&2; usage 2 ;;
	esac
done

[ -f "$OVERLAY" ] || fail "run this from the deploy/ directory (no $OVERLAY here)"
[ -f "$ENV_FILE" ] || fail "no $ENV_FILE here: copy .env.example to .env and fill it in first"
[ -z "$TLS_DOMAIN" ] || [ -z "$WITH_PORT" ] || fail "--tls and --port are two ways of reaching the server; choose one"

# Asked before anything else, because every docker compose exec and run below hands the container
# this script's standard input: answers piped in would be read by the first of them instead.
if [ -n "$ADOPT" ]; then
	echo "This tells the application that the git server is its own and used for nothing else."
	echo "From its next start it closes every account and repository on it that it has no record of:"
	echo "sign-in is forbidden to such accounts, and such repositories are made private and emptied of"
	echo "collaborators. No repository is deleted."
	printf 'Is this git server used for nothing but this installation? Type yes: '
	read -r first || first=
	[ "$first" = yes ] || fail "not adopted: nothing was done"
	printf 'Type adopt to record it: '
	read -r second || second=
	[ "$second" = adopt ] || fail "not adopted: nothing was done"
	echo
fi

# The last value .env gives a name, without the quotes a value may carry.
env_get() {
	sed -n "s/^$1=//p" "$ENV_FILE" | tail -n 1 | sed -e 's/^"\(.*\)"$/\1/' -e "s/^'\(.*\)'\$/\1/"
}

# Writes NAME=value into .env, in place of the line it had or at the end. The value is handed to awk
# in its environment, never on its command line, and the file is written whole at mode 600 and moved
# into place.
env_set() {
	tmp="$ENV_FILE.new.$$"
	(
		umask 077
		SET_VALUE=$2 awk -v name="$1" '
			BEGIN { value = ENVIRON["SET_VALUE"]; done = 0 }
			index($0, name "=") == 1 { if (!done) print name "=" value; done = 1; next }
			{ print }
			END { if (!done) print name "=" value }
		' "$ENV_FILE" > "$tmp"
	) || { rm -f "$tmp"; fail "could not write $ENV_FILE"; }
	chmod 600 "$tmp" && mv -f "$tmp" "$ENV_FILE" || { rm -f "$tmp"; fail "could not replace $ENV_FILE"; }
}

# 64 hexadecimal digits from the system's random source.
random_hex() {
	od -An -N32 -tx1 /dev/urandom | tr -d ' \n'
}

SEP=${COMPOSE_PATH_SEPARATOR:-:}

# Adds an overlay to COMPOSE_FILE once, after the ones already named.
compose_file_add() {
	current=$(env_get COMPOSE_FILE)
	[ -n "$current" ] || current=docker-compose.yml
	case "$SEP$current$SEP" in
	*"$SEP$1$SEP"*) return 0 ;;
	esac
	env_set COMPOSE_FILE "$current$SEP$1"
	echo "==> COMPOSE_FILE now names $1"
}

compose_file_has() {
	case "$SEP$(env_get COMPOSE_FILE)$SEP" in
	*"$SEP$1$SEP"*) return 0 ;;
	esac
	return 1
}

# --- 1. Which files, and where people reach the server -----------------------------------------
compose_file_add "$OVERLAY"
if [ -n "$TLS_DOMAIN" ]; then
	compose_file_has docker-compose.tls.yml \
		|| fail "--tls needs the TLS overlay: docker-compose.tls.yml is not in COMPOSE_FILE (see 'Enabling HTTPS' in docs/INSTALL.md)"
	compose_file_add "$TLS_OVERLAY"
	env_set SILEXGIS_GIT_DOMAIN "$TLS_DOMAIN"
	[ -n "$PUBLIC_URL" ] || PUBLIC_URL="https://$TLS_DOMAIN"
fi
[ -z "$WITH_PORT" ] || compose_file_add "$PORT_OVERLAY"

[ -n "$PUBLIC_URL" ] || PUBLIC_URL=$(env_get SILEXGIS_GIT_PUBLIC_URL)
if [ -z "$PUBLIC_URL" ] && [ -t 0 ]; then
	printf 'Where will people clone from? (the https address of the git server): '
	read -r PUBLIC_URL
fi
[ -n "$PUBLIC_URL" ] || fail "say where people reach the git server: --public-url https://git.example.org (or --tls <name>)"
case "$PUBLIC_URL" in
https://?*) ;;
http://127.0.0.1 | http://127.0.0.1[:/]* | http://localhost | http://localhost[:/]* | http://\[::1\] | http://\[::1\][:/]*) ;;
*) fail "the public address must be https (plain http only for this machine itself): $PUBLIC_URL" ;;
esac
[ "$PUBLIC_URL" = "$(env_get SILEXGIS_GIT_PUBLIC_URL)" ] || {
	env_set SILEXGIS_GIT_PUBLIC_URL "$PUBLIC_URL"
	echo "==> SILEXGIS_GIT_PUBLIC_URL=$PUBLIC_URL"
}

SERVICE_USER=$(env_get SILEXGIS__Pipeline__GitServer__ServiceUser)
[ -n "$SERVICE_USER" ] || SERVICE_USER=silexgis-service
NO_REPLY=$(env_get SILEXGIS__Pipeline__GitServer__NoReplyDomain)
[ -n "$NO_REPLY" ] || NO_REPLY=users.git.invalid

# Until this script has written it, the overlay cannot resolve without the password it insists on.
# The steps below touch only the git server, which never reads it; the stack is restarted at the
# end without this stand-in, from .env.
if [ -z "$(env_get SILEXGIS_GIT_SERVICE_PASSWORD)" ]; then
	SILEXGIS_GIT_SERVICE_PASSWORD=not-set-up-yet
	export SILEXGIS_GIT_SERVICE_PASSWORD
fi
docker compose config --quiet || fail "the compose files do not resolve with the git server's overlay (see above)"

# --- 2. The server's own secret key, before it first starts --------------------------------------
echo "==> Preparing the git server's configuration"
docker compose stop git >/dev/null 2>&1 || true
key_state=$(
	SECRET_KEY=$(random_hex) docker compose run --rm --no-deps -T -e SECRET_KEY --entrypoint sh git -c '
		set -e
		had=no; [ -f "$GITEA_APP_INI" ] && had=yes
		/usr/local/bin/docker-setup.sh >/dev/null 2>&1
		empty() { grep -Eq "^[[:space:]]*SECRET_KEY[[:space:]]*=[[:space:]]*$" "$GITEA_APP_INI"; }
		if empty; then
			FORGEJO__security__SECRET_KEY="$SECRET_KEY" environment-to-ini --config "$GITEA_APP_INI" >/dev/null 2>&1
			state=made
		elif [ "$had" = no ]; then
			state=made
		else
			state=kept
		fi
		empty && exit 3
		grep -Eq "^[[:space:]]*SECRET_KEY[[:space:]]*=" "$GITEA_APP_INI" || exit 3
		echo "$state"
	' 2>/dev/null
) || fail "could not prepare the git server's configuration (its secret key is not set)"
case "$key_state" in
*made*) echo "    its secret key: made" ;;
*) echo "    its secret key: already there, kept" ;;
esac

# --- 3. Started, and answering ---------------------------------------------------------------
echo "==> Starting the git server"
docker compose up -d --wait git >/dev/null 2>&1 || fail "the git server did not become healthy: docker compose logs git"

# A request to the git server, made from inside its own container so it needs no port. Every detail
# of it, the credential and the body included, is read by curl from standard input.
inside_curl() {
	docker compose exec -T git curl -K -
}

# --- 4. The application's account ------------------------------------------------------------
if docker compose exec -T git forgejo admin user list --admin 2>/dev/null | awk -v u="$SERVICE_USER" 'NR > 1 && $2 == u { found = 1 } END { exit !found }'; then
	echo "==> The account $SERVICE_USER is there"
elif docker compose exec -T git forgejo admin user list 2>/dev/null | awk -v u="$SERVICE_USER" 'NR > 1 && $2 == u { found = 1 } END { exit !found }'; then
	fail "an account named $SERVICE_USER is on this git server and is not an administrator: it was not made by this script"
else
	# A random password the server makes and nobody reads: the next step replaces it.
	docker compose exec -T git forgejo admin user create --admin --username "$SERVICE_USER" \
		--email "$SERVICE_USER@$NO_REPLY" --random-password --random-password-length 48 \
		--must-change-password=false >/dev/null 2>&1 \
		|| fail "could not make the account $SERVICE_USER on the git server"
	echo "==> Made the account $SERVICE_USER, an administrator of the git server"
fi

# --- 5. A new password ------------------------------------------------------------------------
TOKEN_NAME="silexgis-set-up-$(date -u +%Y%m%d%H%M%S)-$$"
TOKEN=$(docker compose exec -T git forgejo admin user generate-access-token --username "$SERVICE_USER" \
	--token-name "$TOKEN_NAME" --scopes write:admin --raw 2>/dev/null) \
	|| fail "could not make a token for $SERVICE_USER"
TOKEN=$(printf '%s' "$TOKEN" | tr -d '\r\n')
[ -n "$TOKEN" ] || fail "the git server made no token for $SERVICE_USER"
PASSWORD=$(random_hex)

status=$(printf '%s\n' \
	"url = \"http://127.0.0.1:3000/api/v1/admin/users/$SERVICE_USER\"" \
	'request = "PATCH"' \
	"header = \"Authorization: token $TOKEN\"" \
	'header = "Content-Type: application/json"' \
	"data = \"{\\\"password\\\":\\\"$PASSWORD\\\",\\\"must_change_password\\\":false,\\\"login_name\\\":\\\"$SERVICE_USER\\\",\\\"source_id\\\":0}\"" \
	'silent' 'output = "/dev/null"' 'write-out = "%{http_code}"' | inside_curl) || status=unreachable
[ "$status" = 200 ] || fail "the git server did not take the new password (answered $status); the old one still holds"

status=$(printf '%s\n' \
	"url = \"http://127.0.0.1:3000/api/v1/users/$SERVICE_USER/tokens/$TOKEN_NAME\"" \
	'request = "DELETE"' \
	"user = \"$SERVICE_USER:$PASSWORD\"" \
	'silent' 'output = "/dev/null"' 'write-out = "%{http_code}"' | inside_curl) || status=unreachable
[ "$status" = 204 ] || echo "    note: the set-up token $TOKEN_NAME could not be deleted (answered $status); delete it on the git server" >&2
TOKEN=

status=$(printf '%s\n' \
	'url = "http://127.0.0.1:3000/api/v1/admin/users?limit=1"' \
	"user = \"$SERVICE_USER:$PASSWORD\"" \
	'silent' 'output = "/dev/null"' 'write-out = "%{http_code}"' | inside_curl) || status=unreachable
[ "$status" = 200 ] || fail "the new password does not sign in to the git server (answered $status)"

env_set SILEXGIS_GIT_SERVICE_PASSWORD "$PASSWORD"
PASSWORD=
chmod 600 "$ENV_FILE"
echo "==> A new password for $SERVICE_USER is in $ENV_FILE as SILEXGIS_GIT_SERVICE_PASSWORD (mode 600)"
unset SILEXGIS_GIT_SERVICE_PASSWORD

# --- --adopt ---------------------------------------------------------------------------------
if [ -n "$ADOPT" ]; then
	docker compose exec -T db psql -U silexgis -d silexgis -v ON_ERROR_STOP=1 -q -c "
		insert into git_server_state (id, adopted_at, findings, sync_alert_level, updated_at)
		values (1, now(), '{}', 0, now())
		on conflict (id) do update set adopted_at = now(),
			last_sync_error = case when git_server_state.last_sync_error = 'git_server.in_use' then null
			                       else git_server_state.last_sync_error end,
			updated_at = now();" >/dev/null \
		|| fail "could not record it: start the application once with the git server switched on, then run this again"
	echo "==> Recorded: this git server is the installation's own"
fi

# --- 6. The application reads the new password -------------------------------------------------
if docker compose ps --status running --services 2>/dev/null | grep -qx api; then
	echo "==> Restarting the stack so the application reads it"
	docker compose up -d >/dev/null 2>&1 || fail "the stack did not restart: docker compose up -d"
	echo "==> Done. The administration's git server page says how the application finds it."
else
	echo "==> Done. Start the stack: docker compose up -d"
fi
