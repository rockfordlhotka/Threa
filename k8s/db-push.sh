#!/bin/bash
set -e

# Copy a local SQLite database to the Kubernetes pod, replacing the live one, and restart the app
# Usage: ./db-push.sh [local-db-path]
#   local-db-path: Path to local database (default: ../threa.db)
#
# The live database runs in WAL mode and the app holds it open. Replacing threa.db under a running
# app, or leaving its old -wal/-shm files beside the new one, can lose or corrupt data. So: stop the
# app (scale to 0), upload and swap through a short-lived helper pod on the data volume (deleting
# the old WAL files), then start the app again; a failure part way still starts it again. The app is
# down for a minute or so: do it when nobody is playing.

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

# The app must not have the database open during the swap (an open connection can write to, or on
# closing delete, the new file's WAL), so: stop it, swap through a short-lived helper pod that mounts
# the data volume as the app's user, then start it again. Whatever happens, the app is started again.
HELPER="threa-db-push"
restore() {
    MSYS_NO_PATHCONV=1 kubectl delete pod "$HELPER" -n "$NAMESPACE" --ignore-not-found --wait=true >/dev/null 2>&1 || true
    kubectl scale deployment/threa -n "$NAMESPACE" --replicas=1 >/dev/null
}
trap restore EXIT

echo "Stopping the app..."
kubectl scale deployment/threa -n "$NAMESPACE" --replicas=0
for i in $(seq 1 60); do
    if [[ -z "$(kubectl get pods -n "$NAMESPACE" -l "$POD_LABEL" -o name)" ]]; then
        break
    fi
    if [[ $i == 60 ]]; then
        echo "Error: the app's pod didn't stop within 2 minutes."
        exit 1
    fi
    sleep 2
done

echo "Starting a helper pod on the data volume..."
MSYS_NO_PATHCONV=1 kubectl run "$HELPER" -n "$NAMESPACE" --image=busybox:1.36 --restart=Never --overrides='{
  "spec": {
    "securityContext": { "runAsUser": 1654, "runAsGroup": 1654, "fsGroup": 1654 },
    "containers": [{
      "name": "helper", "image": "busybox:1.36", "command": ["sleep", "600"],
      "volumeMounts": [{ "name": "data", "mountPath": "/app/data" }]
    }],
    "volumes": [{ "name": "data", "persistentVolumeClaim": { "claimName": "threa-data" } }]
  }
}'
kubectl wait --for=condition=Ready "pod/$HELPER" -n "$NAMESPACE" --timeout=180s

echo "Uploading the database..."
MSYS_NO_PATHCONV=1 kubectl cp "$LOCAL_DB" "$NAMESPACE/$HELPER:$UPLOAD_PATH"

echo "Swapping it in (removing the old WAL files)..."
MSYS_NO_PATHCONV=1 kubectl exec -n "$NAMESPACE" "$HELPER" -- sh -c \
    "rm -f $REMOTE_PATH-journal $REMOTE_PATH-wal $REMOTE_PATH-shm && mv $UPLOAD_PATH $REMOTE_PATH"

echo "Starting the app again..."
trap - EXIT
restore
kubectl rollout status deployment/threa -n "$NAMESPACE"

echo ""
echo "Done! Database pushed and the app restarted."
