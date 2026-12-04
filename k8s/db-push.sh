#!/bin/bash
set -e

# Copy a local SQLite database to the Kubernetes pod, replacing the live one, and restart the app
# Usage: ./db-push.sh [local-db-path]
#   local-db-path: Path to local database (default: ../threa.db)
#
# The live database runs in WAL mode and the app holds it open. Replacing threa.db under a running
# app, or leaving its old -wal/-shm files beside the new one, can lose or corrupt data. So: upload
# under a temporary name first, swap it in and delete the old WAL files in one step, then restart
# the app at once so nothing keeps writing to the old database. Do it when nobody is playing.

# Use pwd -W for Windows-compatible paths in Git Bash, fall back to pwd
get_path() {
    pwd -W 2>/dev/null || pwd
}

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && get_path)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && get_path)"
LOCAL_DB="${1:-$REPO_ROOT/threa.db}"
REMOTE_PATH="/app/data/threa.db"
UPLOAD_PATH="/app/data/threa.db.upload"
NAMESPACE="threa"
POD_LABEL="app.kubernetes.io/name=threa"

if [[ ! -f "$LOCAL_DB" ]]; then
    echo "Error: Local database not found at $LOCAL_DB"
    exit 1
fi

if [[ -f "$LOCAL_DB-wal" ]]; then
    echo "Error: $LOCAL_DB has a -wal file beside it: changes not yet in the main file would be left behind."
    echo "Checkpoint it first: sqlite3 \"$LOCAL_DB\" \"PRAGMA wal_checkpoint(TRUNCATE);\""
    exit 1
fi

# Get the pod name
POD=$(kubectl get pod -n "$NAMESPACE" -l "$POD_LABEL" -o jsonpath='{.items[0].metadata.name}')

if [[ -z "$POD" ]]; then
    echo "Error: No pod found in namespace $NAMESPACE with label $POD_LABEL"
    exit 1
fi

echo "Source: $LOCAL_DB"
echo "Target: $POD:$REMOTE_PATH"
echo ""
echo "This overwrites the live database (back it up first: ./db-pull.sh <backup-path>)"
echo "and restarts the app. Do it when nobody is playing."

read -p "Continue? [y/N] " -n 1 -r
echo ""

if [[ ! $REPLY =~ ^[Yy]$ ]]; then
    echo "Aborted."
    exit 1
fi

echo "Uploading database to the pod..."
MSYS_NO_PATHCONV=1 kubectl cp "$LOCAL_DB" "$NAMESPACE/$POD:$UPLOAD_PATH"

echo "Swapping it in (removing the old WAL files)..."
MSYS_NO_PATHCONV=1 kubectl exec -n "$NAMESPACE" "$POD" -- sh -c \
    "rm -f $REMOTE_PATH-journal $REMOTE_PATH-wal $REMOTE_PATH-shm && mv $UPLOAD_PATH $REMOTE_PATH"

echo "Restarting the app so nothing keeps the old database open..."
kubectl rollout restart deployment/threa -n "$NAMESPACE"
kubectl rollout status deployment/threa -n "$NAMESPACE"

echo ""
echo "Done! Database pushed to $POD and the app restarted."
