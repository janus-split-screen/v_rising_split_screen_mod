#!/usr/bin/env bash
# Runs a command in a network of its own: loopback, and an interface that leads nowhere, because the game's server
# crashes on a machine without any. Nothing outside can be reached.
set -eu
exec unshare --user --map-current-user --keep-caps --net bash -c \
  'ip link set lo up; ip link add dummy0 type dummy; ip addr add 10.99.0.1/24 dev dummy0; ip link set dummy0 up; exec setpriv --inh-caps=-all --ambient-caps=-all "$@"' sh "$@"
