#!/bin/bash
# Compila o app sem assinatura e gera ipad/SegundaTela.ipa. Precisa de um Mac com Xcode e XcodeGen.
set -euo pipefail
cd "$(dirname "$0")/../ipad"
xcodebuild -version
xcodegen generate
xcodebuild -project SegundaTela.xcodeproj -scheme SegundaTela -configuration Release \
  -sdk iphoneos -destination generic/platform=iOS -derivedDataPath saida CODE_SIGNING_ALLOWED=NO build > compilacao.txt 2>&1 \
  || { grep -E "error:" compilacao.txt | sort -u | head -9 | sed "s/^/::error::/"; tail -40 compilacao.txt; exit 1; }
rm -rf Payload SegundaTela.ipa && mkdir Payload
cp -R saida/Build/Products/Release-iphoneos/SegundaTela.app Payload/
zip -qry SegundaTela.ipa Payload
ls -l SegundaTela.ipa
