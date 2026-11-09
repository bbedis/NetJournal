#!/bin/sh
set -eu

: "${API_KEY:?API_KEY must be provided to the frontend proxy}"
exec /docker-entrypoint.sh "$@"
