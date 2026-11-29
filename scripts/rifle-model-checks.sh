#!/usr/bin/env bash
#
# The rifle's models (#132, docs/LOADOUT_V2.md §11 LR8): scripts/weapon-model-checks.sh rifle.
exec "$(dirname "${BASH_SOURCE[0]}")/weapon-model-checks.sh" rifle "$@"
