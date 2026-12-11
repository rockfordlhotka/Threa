#!/bin/bash
set -e

# Build and push Threa Docker image
# Usage: ./build.sh [tag]
#   tag: Optional image tag (default: latest)
# The image is also tagged with the version (VersionPrefix in Directory.Build.props), and the
# git commit is built into it, so the app shows which build is running.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(dirname "$SCRIPT_DIR")"
IMAGE_NAME="rockylhotka/threa"
TAG="${1:-latest}"

VERSION="$(sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' "$REPO_ROOT/Directory.Build.props" | head -n 1)"
if [[ -z "$VERSION" ]]; then
    echo "No VersionPrefix in Directory.Build.props" >&2
    exit 1
fi
REVISION="$(git -C "$REPO_ROOT" rev-parse HEAD 2>/dev/null || true)"
if [[ -n "$(git -C "$REPO_ROOT" status --porcelain 2>/dev/null)" ]]; then
    echo "Warning: the working tree has uncommitted changes; the image won't match commit ${REVISION:0:7}." >&2
fi

echo "Building $IMAGE_NAME:$TAG (version $VERSION, commit ${REVISION:0:7})..."
docker build --build-arg "SOURCE_REVISION=$REVISION" -t "$IMAGE_NAME:$TAG" -t "$IMAGE_NAME:$VERSION" "$REPO_ROOT"

echo ""
echo "Pushing $IMAGE_NAME:$TAG and $IMAGE_NAME:$VERSION..."
docker push "$IMAGE_NAME:$TAG"
docker push "$IMAGE_NAME:$VERSION"

echo ""
echo "Done! Image pushed: $IMAGE_NAME:$TAG ($VERSION)"
echo ""
echo "To deploy, run: ./deploy.sh"
