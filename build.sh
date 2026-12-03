#!/bin/sh
set -eu
cd "$(dirname "$0")"
case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*)
        if command -v py >/dev/null 2>&1; then exec py -3 Build/bootstrap.py "$@"; fi
        exec python Build/bootstrap.py "$@"
        ;;
    *) exec python3 Build/bootstrap.py "$@" ;;
esac
