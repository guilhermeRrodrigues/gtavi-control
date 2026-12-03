# GtaviControl

Use **teclado e mouse** para jogar o **GTA VI no PC**, mesmo que o jogo aceite só controle.
O app cria um **controle Xbox virtual** (via ViGEmBus) e traduz suas teclas e o mouse para os botões do **esquema Default do GTA VI**. As teclas seguem o padrão que todo jogador de GTA no PC já conhece (GTA V).

> **Situação do jogo (dez/2026):** a versão de PC do GTA VI ainda não foi anunciada. Os consoles não aceitam teclado e mouse. Se a versão de PC vier com teclado e mouse nativos, o app continua útil pelos combos de uma tecla (Focus, trocar Jason/Lucia, Zombix, Auto Drive…) e por permitir jogar com o layout que você quiser.

---

## Instalação

1. Baixe **`GtaviControl-Setup-vX.Y.Z.exe`** na última [release](../../releases) e execute.
   - O instalador coloca o app em *Arquivos de Programas*, cria atalhos e **instala o driver ViGEmBus 1.22 automaticamente** se ele ainda não estiver no PC.
   - Se o Windows pedir, reinicie o PC.
2. Abra o **GtaviControl**. A aba **Status** deve mostrar "✅ Conectado".
3. Abra o jogo, volte ao GtaviControl e clique em **🎯 Focar (5 s)** (aba Status ou ícone da bandeja). Troque para a janela do jogo antes de acabar a contagem: a janela em foco no fim da contagem vira o alvo. O nome do executável também é salvo em **Opções**, e nas próximas vezes o jogo é reconhecido sozinho.
4. Calibre a mira na aba **Mouse / Mira**.
5. Siga a aba **Checklist de teste** (ou [`docs/CHECKLIST.md`](docs/CHECKLIST.md)).

**Versão portátil (zip):** extraia e abra o `GtaviControl.exe`. Se faltar o driver, clique em **Instalar driver agora** na aba Status. O instalador do driver vem na pasta `drivers`.

Requisitos: Windows 10/11 x64. Se o jogo rodar como administrador, abra o GtaviControl como administrador também.

## Teclas principais

| Tecla | Função |
|---|---|
| **F12** | Liga/desliga o mapeamento (o controle fica neutro) |
| **F** | Entra no veículo e troca o contexto para *Veículo* ao soltar. No veículo, sai e volta para *A pé*. Com a [detecção pela memória](#detecção-automática-a-pé--no-carro) ligada, o contexto muda sozinho e o F só aperta Y |
| **F6** ou **`** / **F8** / **F7** | Força *A pé* / *Veículo* / *Aeronave* |

O mapeamento só funciona com o jogo em foco: a janela escolhida com **🎯 Focar** ou um executável da lista em Opções. Um indicador no canto da tela mostra o estado, o contexto e a contagem do Focar.

### A pé (inclui combate, corpo a corpo, natação e paraquedas)
| Tecla | Controle | Ação |
|---|---|---|
| W A S D | LS | Mover (diagonal normalizada) |
| Alt (segurar) | LS a 40% | Andar devagar |
| Shift | LS (clique) | Correr / nadar rápido |
| Espaço | A | Pular, escalar, bloquear (segurar), esquivar, superfície, abrir paraquedas |
| Ctrl | B | Agachar. Segurar = sentar/encostar |
| Q | RB | Cobertura. Segurar = mergulhar / render-se |
| E | Y | Interagir (portas, itens), troca rápida de arma |
| F | Y | Entrar no veículo |
| R | X | Soco/chute. Segurar = golpe forte, takedown, desvirar carro |
| Mouse | RS | Câmera / mira |
| Botão direito / esquerdo | LT / RT | Mirar / atirar, agarrar, granada |
| Botão do meio | RS (clique) | Zoom / arco. Com mira = inspecionar |
| C | RS (clique) | Olhar para trás (segurar) |
| Caps Lock | LS + RS | **Focus** |
| Tab | LB | Toque = guardar arma. Segurar = **roda de armas** (o mouse escolhe o slot) |
| G | RB | Segurar = arremesso rápido de explosivo |
| Roda (mirando) | D-pad ↑/↓ | Zoom da luneta |
| Mouse lateral 1 / 2 | D-pad ← / → | Trocar ombro / detonar |
| ↑ | D-pad ↑ | Celular. Segurar = WAiNK |
| Z ou ↓ | D-pad ↓ | HUD. Segurar = navegação rápida |
| T | D-pad → | Menu do parceiro (segurar) |
| F2 | macro | **Trocar Jason/Lucia** |
| 4 / 5 | macro | Zombix / adrenalina |
| M / Esc ou P | View / Menu | Mapa / pausa |

### Veículo (carro, moto, bike, barco)
| Tecla | Controle | Ação |
|---|---|---|
| W / S | RT / LT | Acelerar / frear-ré |
| A / D | LS | Direção |
| Shift / Ctrl | LS ↑ / ↓ | Inclinar (moto/bike/no ar). Empinar = W + Ctrl |
| Espaço | A | Freio de mão |
| E | LS (clique) | Buzina / nitro |
| H | B | Faróis. Segurar = abaixar |
| X | B | Abaixar (segurar) |
| F | Y | Sair. Segurar = parar e sair. 2x = pular |
| R | X | Bater com a porta / chutar |
| Botão esquerdo | RB | Atirar do veículo |
| Botão direito / Tab | LB | Sacar arma / arma do veículo |
| C / botão do meio | RS (clique) | Olhar para trás / gritar |
| Q | D-pad ← | Menu do veículo / rádio (segurar) |
| ← / → | D-pad | Setas |
| F5 | macro | Auto Drive (experimental) |

### Aeronave (F7)
| Tecla | Controle | Ação |
|---|---|---|
| W / S | RT / LT | Acelerar-subir / desacelerar-descer |
| A / D | X / B | Leme / girar |
| Numpad 8/5/4/6 ou I/K/J/L | LS | Arfagem / rolagem |
| G | LS (clique) | Trem de pouso |
| Botão esquerdo / Tab | RB / LB | Atirar / escolher arma |
| F | Y | Sair |

> ⚠ **Recarregar:** nenhum guia de controles do GTA VI lista um botão de recarregar. Descubra no jogo e crie o bind na aba **Binds**.

Todos os binds podem ser editados na aba **Binds** (com captura de tecla). Macros e transições de contexto ficam no JSON do perfil, em `%AppData%\GtaviControl\profiles\gtavi-default.json`. Depois de editar o arquivo, use **Recarregar arquivo**.

## Detecção automática (a pé / no carro)

Por padrão o app **adivinha** o contexto pela tecla F. Isso erra quando o personagem não chega a entrar no carro, é arrancado dele ou cai da moto. A aba **Detecção** resolve isso lendo o estado real na **memória do jogo**:

1. Abra o jogo e use **🎯 Focar** nele.
2. Na aba **Detecção**, clique em **Iniciar calibração** e volte ao jogo.
3. A pé, aperte **F9**. Entre num carro e aperte **F10**. Saia e aperte **F9**. Repita umas 3 vezes, esperando cada leitura terminar (o indicador no canto mostra o progresso). **F11** marca "estou numa aeronave" (opcional).
4. Volte à aba, confira o **valor agora** do primeiro candidato entrando e saindo do carro e clique em **Usar o selecionado**.

Depois disso o contexto troca sozinho (o indicador mostra "(auto)"), e F6/F7/F8 continuam disponíveis para corrigir na mão.
- **fixo** (executável + offset): vale também nas próximas vezes que o jogo abrir.
- **temp** (endereço do heap): vale até fechar o jogo; na próxima vez, recalibre.
- Se o valor lido deixar de bater com a calibração (atualização do jogo, por exemplo), o app volta sozinho para a troca pela tecla F e avisa na aba.

O app **só lê** a memória (`ReadProcessMemory`), nunca escreve. Mesmo assim, jogos com anti-cheat podem bloquear ou punir isso: **use só no modo história**. Se o jogo roda como administrador, abra o GtaviControl como administrador também.

## Latência ("sem delay")

O app foi feito para **adicionar menos de 1 ms**, e a medição aparece ao vivo na aba **Status** (p50/p99):

- **Sem polling:** cada tecla ou movimento do mouse atualiza o controle virtual **na hora**, na própria thread de entrada.
- **Repasse 1:1:** apertar e soltar a tecla aperta e solta o botão. O próprio jogo decide entre toque, segurar e toque duplo, então combos como *mirar + Espaço = rolamento* saem naturalmente.
- **Thread em tempo real:** MMCSS "Games" + prioridade *time critical*, sem alocação de memória no caminho quente (sem pausas do GC). Isso é verificado por teste automático.
- O jogo lê o controle uma vez por frame. Essa parte não depende do app.

### Mira com mouse
O mouse vira o analógico direito, e o jogo trata o analógico como velocidade. Nunca fica idêntico a um mouse nativo, mas chega perto. Para isso:
1. No jogo: zona morta mínima, curva linear, sensibilidade máxima.
2. No app: calibre o **anti-deadzone** até o menor movimento do mouse já girar a câmera.
3. Ajuste a **escala total** e a sensibilidade X/Y.

## Avisos
- **Use no modo história.** No modo online, controles virtuais podem ser detectados pelo anti-cheat.
- O ViGEmBus foi descontinuado pelo autor em 2023, mas a versão 1.22 continua funcionando no Windows 10/11. O driver é © Nefarius Software Solutions e.U., licença BSD-3-Clause (incluída em `licenses/`). Ele não é removido ao desinstalar o app.
- Projeto independente, **sem afiliação com a Rockstar Games/Take-Two**.

## Desenvolvimento

```
src/GtaviControl.Core     motor de mapeamento (sem Win32, testável em qualquer SO)
src/GtaviControl.Input    Raw Input, thread de baixa latência, foco do jogo, ClipCursor
src/GtaviControl.Output   controle virtual (ViGEmBus)
src/GtaviControl.App      interface WPF, bandeja e overlay
tests/                    xUnit (inclui testes de zero alocação e de desempenho)
profiles/                 perfil padrão (embutido no app)
```

```bash
dotnet test tests/GtaviControl.Core.Tests
dotnet publish src/GtaviControl.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

Para publicar uma release, crie uma tag `vX.Y.Z` e faça push dela. O GitHub Actions gera o instalador (Inno Setup + ViGEmBus) e o zip, testa a instalação de verdade num Windows limpo e publica.

Licença: MIT.
