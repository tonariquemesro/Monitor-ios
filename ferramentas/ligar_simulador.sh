#!/bin/bash
# Uso: ligar_simulador.sh "Pro Max"
# Liga o simulador mais novo com esse nome, espera ficar pronto e escreve o identificador dele.
set -euo pipefail
ID=$(xcrun simctl list devices available -j | python3 -c "import json,sys; print([d['udid'] for r in json.load(sys.stdin)['devices'].values() for d in r if sys.argv[1] in d['name']][-1])" "$1")
xcrun simctl bootstatus "$ID" -b >&2
echo "$ID"
