# SegundaTela

Usa um iPad ou iPhone como segunda tela do Windows pelo cabo, a até 120 Hz, com toque e Apple Pencil.

Os 120 Hz dependem do aparelho: iPad Pro e iPhone Pro têm tela ProMotion; os demais costumam ficar em 60 Hz.

## Instalar no PC

1. Abra `publicado\Instalar.cmd`. Ele cria o atalho na área de trabalho.
2. Na janela do programa, clique em **Instalar o driver** e aceite a permissão de administrador. É só na primeira vez.

O PC precisa do suporte da Apple para cabo USB, que vem com o iTunes ou com o app Dispositivos Apple da Microsoft Store.

## Instalar no iPhone ou iPad

O app só pode ser compilado em um Mac. Dois serviços na nuvem fazem isso a partir do repositório no GitHub:
o [Codemagic](https://codemagic.io) (`codemagic.yaml`) e o GitHub Actions (`.github/workflows/ipad.yml`).

1. No Codemagic, abra o projeto e clique em **Start new build**.
2. Quando terminar, baixe `SegundaTela.ipa` em **Artifacts**.
3. Abra o [iloader](https://github.com/nab138/iloader) no PC, ligue o aparelho desbloqueado pelo cabo, entre com o seu Apple ID, selecione o aparelho e use **Import IPA**.
4. No aparelho, ative **Ajustes > Privacidade e Segurança > Modo de Desenvolvedor** e reinicie.
5. Em **Ajustes > Geral > VPN e Gerenciamento de Dispositivo**, confie no seu Apple ID.

### Renovar toda semana

Com Apple ID grátis, o app vence em 7 dias. Ligue o iPhone, o iPad ou os dois no cabo, desbloqueie e clique em **Instalar** na janela
do SegundaTela. Ele opera o iloader sozinho e mostra até quando o app funciona. Um aviso aparece perto do relógio quando estiver para vencer.

O botão precisa do iloader em inglês com o login salvo (**Save Credentials**). A Apple pode pedir o código de 6 números de vez em quando.
Num aparelho novo, os passos 4 e 5 continuam sendo feitos nele.

## Usar

Ligue o cabo, toque em **Confiar** no aparelho e abra o SegundaTela nos dois aparelhos. A imagem aparece sozinha.

- O alto da janela mostra se o iPhone, o iPad e o hub estão conectados, e se cada aparelho está direto no PC ou pelo hub.
- O iPhone e o iPad podem ser usados juntos, cada um como uma tela. Quando um entra ou sai, a imagem do outro pisca por um instante.
- Fechar a janela no PC não interrompe a transmissão. Para encerrar, use o ícone perto do relógio.
- Se os textos ficarem pequenos ou grandes demais, mude **Tamanho dos textos** no programa do PC. Só a tela do aparelho muda.
- A primeira conexão de cada aparelho demora alguns segundos a mais, enquanto o Windows cria um monitor na resolução dele.
- O tamanho dos textos também pode ser mudado em Configurações > Sistema > Tela do Windows.
- O toque não funciona sobre janelas abertas como administrador. É uma proteção do Windows.
- Vídeos protegidos (Netflix e outros) podem aparecer pretos.

## HDMI (só no iPad)

O iPad não tem entrada HDMI, e um cabo HDMI para USB-C ligado direto não mostra imagem. É preciso uma placa de captura
USB-C do tipo UVC: ligue o HDMI do PC na placa, a placa no iPad, e toque em **Usar placa de captura HDMI** no app.
Nesse modo o Windows vê um monitor comum e o programa do PC não é usado. A taxa máxima é a da placa, e não há toque.

## Problemas

**A internet do PC para ao ligar o iPhone.** O Windows pode preferir a internet do iPhone ao Wi-Fi.
Desligue o Acesso Pessoal no iPhone ou, no Windows, desative o adaptador "Apple Mobile Device Ethernet".

**O aparelho não aparece quando ligado em um hub.** A entrada do hub e o cabo precisam passar dados. Em muitos hubs a entrada tipo C
(marcada PD) serve só para o carregador: use uma das entradas USB comuns. Em hub USB 2.0, os aparelhos dividem a mesma velocidade.

**A imagem congela no aparelho.** O app 0.1.0 podia travar depois de alguns minutos. Clique em **Instalar** para passar para o 0.2 ou mais novo,
que se recupera sozinho. O número de quadros/s na janela do PC é o que o aparelho realmente mostrou.

O registro fica em `%APPDATA%\SegundaTela\log.txt`, com a versão do app e um resumo por minuto de uso.

Para remover o monitor virtual, rode em um terminal de administrador: `SegundaTela.exe --remover-driver`

## Para quem for mexer no código

| Pasta | Conteúdo |
|---|---|
| `pc/SegundaTela` | Programa do Windows (C#, .NET 9). `pc/Gerar.ps1` recria a pasta `publicado`. |
| `pc/driver` | [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) 26.12.3, sem alterações. |
| `ipad` | App do iPhone e iPad (Swift, iOS 17 ou mais novo). |
| `ferramentas` | Um iPad e um PC simulados, para testar um lado sem o outro. |

Teste sem iPad: rode `python ferramentas/ipad_falso.py` e, em outro terminal, `SegundaTela.exe --teste --tcp 127.0.0.1:27500`.
Para simular dois aparelhos, rode o primeiro comando de novo com `--porta 27501` e use `--tcp 127.0.0.1:27500,127.0.0.1:27501`.
