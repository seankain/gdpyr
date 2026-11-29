#!/usr/bin/env bash
#
# The pump's models (#133, docs/LOADOUT_V2.md §11 LR8): scripts/weapon-model-checks.sh pump.
exec "$(dirname "${BASH_SOURCE[0]}")/weapon-model-checks.sh" pump "$@"
