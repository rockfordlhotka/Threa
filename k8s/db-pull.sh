#!/bin/bash
set -e

# Copy the SQLite database from the Kubernetes pod to a local file (a backup, or a copy to test on)
# Usage: ./db-pull.sh [-y] [local-db-path]
#   -y:            overwrite an existing local file without asking
#   local-db-path: where to save it (default: ../threa.db)
#
# The live database runs in WAL mode: recent writes can sit in threa.db-wal until SQLite
# checkpoints them into threa.db. Copying threa.db alone can miss them, so this copies the
# database and its -wal/-shm files in one tar stream, then (with sqlite3 installed locally)
# checkpoints the copy into a single file and checks its integrity, retrying a torn copy.

# Use pwd -W for Windows-compatible paths in Git Bash, fall back to pwd
get_path() {
    pwd -W 2>/dev/null || pwd
}

ASSUME_YES=false
if [[ "$1" == "-y" ]]; then
    ASSUME_YES=true
    shift
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && get_path)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && get_path)"
LOCAL_DB="${1:-$REPO_ROOT/threa.db}"
REMOTE_DIR="/app/data"
NAMESPACE="threa"
POD_LABEL="app.kubernetes.io/name=threa"

# Get the pod name
POD=$(kubectl get pod -n "$NAMESPACE" -l "$POD_LABEL" -o jsonpath='{.items[0].metadata.name}')

if [[ -z "$POD" ]]; then
    echo "Error: No pod found in namespace $NAMESPACE with label $POD_LABEL"
    exit 1
fi

echo "Source: $POD:$REMOTE_DIR/threa.db (+ -wal, -shm)"
echo "Target: $LOCAL_DB"
echo ""

if [[ -f "$LOCAL_DB" && "$ASSUME_YES" != true ]]; then
    read -p "Local database exists. Overwrite? [y/N] " -n 1 -r
    echo ""
    if [[ ! $REPLY =~ ^[Yy]$ ]]; then
        echo "Aborted."
        exit 1
    fi
fi

WORK_DIR="$(mktemp -d)"
trap 'rm -rf "$WORK_DIR"' EXIT

HAVE_SQLITE=false
if command -v sqlite3 >/dev/null 2>&1; then
    HAVE_SQLITE=true
fi

for attempt in 1 2 3; do
    rm -rf "$WORK_DIR"/*
    echo "Copying database files from pod (attempt $attempt)..."
    # One tar stream: the database and whichever of its WAL files exist, read back to back. The
    # database and WAL sizes and times are compared before and after: a checkpoint in between can
    # leave a copy that passes the integrity check but misses the latest writes, so that's retried.
    MSYS_NO_PATHCONV=1 kubectl exec -n "$NAMESPACE" "$POD" -- sh -c \
        "cd $REMOTE_DIR && before=\$(stat -c '%n %s %y' threa.db threa.db-wal 2>/dev/null); \
         tar cf - threa.db \$(ls threa.db-wal threa.db-shm 2>/dev/null); \
         after=\$(stat -c '%n %s %y' threa.db threa.db-wal 2>/dev/null); \
         [ \"\$before\" = \"\$after\" ] || echo COPY-CHANGED >&2" \
        2>"$WORK_DIR/.stderr" | tar xf - -C "$WORK_DIR"

    if [[ ! -f "$WORK_DIR/threa.db" ]]; then
        echo "Error: the copy has no threa.db"
        cat "$WORK_DIR/.stderr"
        exit 1
    fi
    if grep -q COPY-CHANGED "$WORK_DIR/.stderr"; then
        echo "The database changed while it was copied."
        if [[ $attempt == 3 ]]; then
            echo "Error: no copy without a write in between after 3 attempts. Try again when the table is idle."
            exit 1
        fi
        sleep 2
        continue
    fi

    if [[ "$HAVE_SQLITE" != true ]]; then
        break
    fi

    # Fold the WAL into the main file, then check it
    RESULT="$(cd "$WORK_DIR" && sqlite3 threa.db "PRAGMA wal_checkpoint(TRUNCATE);" "PRAGMA integrity_check;" 2>&1 | tail -n 1)"
    if [[ "$RESULT" == "ok" ]]; then
        rm -f "$WORK_DIR/threa.db-wal" "$WORK_DIR/threa.db-shm"
        break
    fi
    echo "Integrity check failed ($RESULT); the copy may have been taken mid-write."
    if [[ $attempt == 3 ]]; then
        echo "Error: no consistent copy after 3 attempts. Try again when the table is idle."
        exit 1
    fi
    sleep 2
done

# Replace the local file and any stale WAL files beside it
rm -f "$LOCAL_DB-journal" "$LOCAL_DB-wal" "$LOCAL_DB-shm"
mv "$WORK_DIR/threa.db" "$LOCAL_DB"
if [[ "$HAVE_SQLITE" != true ]]; then
    # Without sqlite3 the WAL can't be folded in: keep it beside the copy (SQLite reads it on open)
    for f in threa.db-wal threa.db-shm; do
        if [[ -f "$WORK_DIR/$f" ]]; then
            mv "$WORK_DIR/$f" "$LOCAL_DB${f#threa.db}"
        fi
    done
    echo ""
    echo "Warning: sqlite3 isn't installed, so the copy wasn't checkpointed or checked."
    echo "Keep $LOCAL_DB together with any -wal/-shm files beside it."
fi

echo ""
echo "Done! Database saved to $LOCAL_DB"
