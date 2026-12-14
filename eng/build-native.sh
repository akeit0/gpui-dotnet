#!/usr/bin/env sh

set -eu

if [ "$#" -lt 1 ] || [ "$#" -gt 3 ]; then
    echo "Usage: $0 <Cargo.toml> [debug|release] [-Fast]" >&2
    exit 2
fi

manifest_path=$1
configuration=${2:-debug}
engine=${3:-}
set -- build --locked --manifest-path "$manifest_path"
case "$engine" in
    -Fast) set -- "$@" --no-default-features --features gpui-fast ;;
    "") ;;
    *) echo "Unknown engine switch: $engine" >&2; exit 2 ;;
esac

case "$configuration" in
    debug)
        ;;
    release)
        set -- "$@" --release
        ;;
    *)
        echo "Configuration must be debug or release." >&2
        exit 2
        ;;
esac

cargo "$@"
