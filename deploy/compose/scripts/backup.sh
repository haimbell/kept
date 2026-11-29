#!/bin/sh
# Nightly pg_dump of Kept's database, run by the `backup` service in docker-compose.prod.yml.
#   backup.sh        run forever: one dump a day, after KEPT_BACKUP_HOUR (UTC, default 3), then prune
#   backup.sh once   one dump now, then prune, and exit
# Dumps are custom format (pg_restore), named kept-YYYYMMDD-HHMMSS.dump; those older than KEPT_BACKUP_KEEP_DAYS (14) go.
# They hold the Data Protection keys and every saved secret, so keep the folder private.
set -eu

dir=/backups
keep_days=${KEPT_BACKUP_KEEP_DAYS:-14}
hour=${KEPT_BACKUP_HOUR:-3}

dump() {
	name="kept-$(date -u +%Y%m%d-%H%M%S).dump"
	partial="$dir/.$name.partial"
	if pg_dump --format=custom --file="$partial"; then
		chmod 600 "$partial"
		mv "$partial" "$dir/$name"
		echo "backup: wrote $name ($(du -h "$dir/$name" | cut -f1))"
	else
		rm -f "$partial"
		echo "backup: pg_dump failed" >&2
		return 1
	fi
	find "$dir" -maxdepth 1 -name 'kept-*.dump' -mtime +"$((keep_days - 1))" -print -delete | sed 's|.*/|backup: pruned |'
}

if [ "${1:-}" = "once" ]; then
	dump
	exit
fi

echo "backup: daily after ${hour}:00 UTC into $dir, keeping $keep_days days"
while true; do
	# Today's dump is taken once the hour has passed, so a restart (or a box that was off at 3am) catches up.
	if [ "$(date -u +%H)" -ge "$hour" ] && ! ls "$dir"/kept-"$(date -u +%Y%m%d)"-*.dump >/dev/null 2>&1; then
		dump || true
	fi
	sleep 600
done
