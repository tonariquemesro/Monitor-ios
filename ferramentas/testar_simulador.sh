#!/bin/bash
# Uso: testar_simulador.sh "Pro Max" iphone
# Abre o app em um simulador, envia um video de teste como se fosse o PC e tira fotos da tela.
set -euo pipefail
cd "$(dirname "$0")/../ipad"
MODELO=$1 NOME=$2
[ -d SegundaTela.xcodeproj ] || xcodegen generate
ID=$(xcrun simctl list devices available -j | python3 -c "import json,sys; print([d['udid'] for r in json.load(sys.stdin)['devices'].values() for d in r if sys.argv[1] in d['name']][-1])" "$MODELO")
xcrun simctl boot "$ID"
xcrun simctl bootstatus "$ID"
xcodebuild -project SegundaTela.xcodeproj -scheme SegundaTela -configuration Debug \
  -destination "id=$ID" -derivedDataPath saida CODE_SIGNING_ALLOWED=NO build > simulador.txt 2>&1 \
  || { grep -E "error:" simulador.txt | sort -u | head -9 | sed "s/^/::error::/"; tail -40 simulador.txt; exit 1; }
xcrun simctl install "$ID" saida/Build/Products/Debug-iphonesimulator/SegundaTela.app
xcrun simctl launch "$ID" br.segundatela.ipad
sleep 5
xcrun simctl io "$ID" screenshot "$NOME-espera.png"
(sleep 12 && xcrun simctl io "$ID" screenshot "$NOME-video.png") &
R=0
python3 ../ferramentas/simular_pc.py 25 2>&1 | tee "resultado-$NOME.txt" || R=1
tail -3 "resultado-$NOME.txt" | sed "s/^/::notice::/"
wait
xcrun simctl shutdown "$ID"
exit $R
