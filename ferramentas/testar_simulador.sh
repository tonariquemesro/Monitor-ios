#!/bin/bash
# Uso: testar_simulador.sh "Pro Max" iphone
# Abre o app em um simulador, envia um video de teste como se fosse o PC e tira fotos da tela.
set -euo pipefail
cd "$(dirname "$0")/../ipad"
MODELO=$1 NOME=$2
[ -d SegundaTela.xcodeproj ] || xcodegen generate
ID=$(bash ../ferramentas/ligar_simulador.sh "$MODELO")
xcodebuild -project SegundaTela.xcodeproj -scheme SegundaTela -configuration Debug \
  -destination "id=$ID" -derivedDataPath saida CODE_SIGNING_ALLOWED=NO build > simulador.txt 2>&1 \
  || { grep -E "error:" simulador.txt | sort -u | head -9 | sed "s/^/::error::/"; tail -40 simulador.txt; exit 1; }
xcrun simctl install "$ID" saida/Build/Products/Debug-iphonesimulator/SegundaTela.app
xcrun simctl launch "$ID" br.segundatela.ipad
sleep 5
# A foto as vezes nunca termina; ela serve so para conferir com os olhos, entao nao pode segurar o teste.
foto() { perl -e 'alarm 25; exec @ARGV' xcrun simctl io "$ID" screenshot "$1" || echo "sem a foto $1"; }
foto "$NOME-espera.png"
(sleep 12 && foto "$NOME-video.png") &
R=0
python3 ../ferramentas/simular_pc.py 25 2>&1 | tee "resultado-$NOME.txt" || R=1
tail -5 "resultado-$NOME.txt" | sed "s/^/::notice::/"
wait
xcrun simctl shutdown "$ID"
exit $R
