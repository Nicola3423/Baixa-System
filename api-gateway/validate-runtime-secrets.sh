#!/bin/sh
set -eu

mkdir -p /tmp/nginx

gateway_token="${GATEWAY_SERVICE_TOKEN:-}"
if [ "${#gateway_token}" -lt 32 ]; then
  echo "GATEWAY_SERVICE_TOKEN is required and must contain at least 32 characters." >&2
  exit 1
fi

normalized_token="$(printf '%s' "$gateway_token" | tr '[:upper:]' '[:lower:]')"
case "$normalized_token" in
  *change-me*|*development*|*dev-only*)
    echo "GATEWAY_SERVICE_TOKEN must not use a development placeholder." >&2
    exit 1
    ;;
esac
