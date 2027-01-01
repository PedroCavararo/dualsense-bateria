# <img src="docs/icone-app.png" width="40" alt=""> DualSense Bateria

<img src="docs/icones.png" width="304" alt="Ícones do programa com 5%, 15%, 35%, 75%, 100% e carregando, nos temas escuro e claro">

Mostra a carga do controle DualSense (PS5) na bandeja do Windows, ao lado do relógio.

É um programa em C# (Windows Forms), em um único arquivo e sem bibliotecas externas. Ele lê os dados direto do controle pela API HID do Windows.

## Recursos

- Porcentagem no ícone, com barra colorida: verde, amarela (até 35%), vermelha (até 15%) ou azul (carregando ou carga completa)
- Raio ao lado do número enquanto o controle está no carregador, inclusive com a carga completa
- Botão para desligar o controle pelo menu (no Bluetooth)
- Conexão por USB e Bluetooth
- Suporte a DualSense e DualSense Edge
- Leitura a cada 30 segundos e quando um dispositivo é conectado ou removido
- Notificação de bateria fraca em 15% e em 5%
- Opção de iniciar com o Windows
- Ícone adaptado ao tema claro ou escuro da barra de tarefas

Com mais de um controle conectado, o ícone mostra o de menor carga, e o menu lista todos.

## Instalação

Requisito: Windows com .NET Framework 4.x (já incluído no Windows 10 e 11).

1. Baixe `DualSenseBateria.cs`, `compilar.bat` e `icone.ico` para a mesma pasta.
2. Execute `compilar.bat`.

O script usa o compilador do próprio .NET Framework, instala o programa em `%LOCALAPPDATA%\DualSenseBateria` e o abre em seguida.

No Windows 11, o ícone pode começar escondido na setinha `^`. Arraste-o para o lado do relógio.

## Uso

| Ícone | Significado |
| :---: | --- |
| <img src="docs/icones/75.png" width="40" alt="75%"> | Carga acima de 35% |
| <img src="docs/icones/35.png" width="40" alt="35%"> | Carga até 35% |
| <img src="docs/icones/15.png" width="40" alt="15%"> | Bateria fraca (até 15%) |
| <img src="docs/icones/carregando.png" width="40" alt="75% com raio e barra azul"> | Carregando |
| <img src="docs/icones/carga-completa.png" width="40" alt="100% com raio e barra azul"> | Carga completa, no cabo |
| <img src="docs/icones/desconectado.png" width="40" alt="traço"> | Nenhum controle conectado |
| <img src="docs/icones/sem-leitura.png" width="40" alt="interrogação"> | Controle encontrado, mas sem leitura da bateria |

Clique com o botão direito no ícone para abrir o menu:

- **Desligar DualSense:** desliga o controle conectado por Bluetooth (para religar, aperte o botão PS)
- **Atualizar agora:** faz uma nova leitura (o duplo clique no ícone faz o mesmo)
- **Iniciar com o Windows:** liga ou desliga a abertura automática
- **Copiar diagnóstico:** copia os detalhes da leitura para investigar problemas
- **Sair:** fecha o programa

## Como funciona

1. A SetupAPI lista os dispositivos HID conectados. O programa procura o fabricante `054C` (Sony) e os modelos `0CE6` (DualSense) e `0DF2` (DualSense Edge).
2. O controle envia pacotes continuamente. O byte da bateria fica em uma posição diferente em cada conexão:

   | Conexão | Pacote | Tamanho | Byte da bateria |
   | --- | --- | --- | --- |
   | USB | `0x01` | 64 bytes | 53 |
   | Bluetooth | `0x31` | 78 bytes | 54 |

3. Nesse byte, os 4 bits baixos são o nível (0 a 10) e os 4 bits altos são o estado (descarregando, carregando, carga completa ou erro).
4. No Bluetooth, o controle começa em um modo simples, que não informa a bateria. Ler o relatório de calibração (`0x05`) ativa o modo completo. Cada pacote é validado por CRC-32.
5. Para desligar, o programa pede ao Windows que encerre a conexão Bluetooth (`IOCTL_BTH_DISCONNECT_DEVICE`). Sem conexão, o controle se apaga.
6. A leitura roda em segundo plano, com tempo limite, para não travar a interface.

## Limitações

- O controle informa a carga em faixas de 10%. O programa mostra o meio da faixa: 75% significa entre 70% e 79%.
- O botão de desligar só funciona no Bluetooth. Pelo cabo USB, não há comando equivalente.
- No Bluetooth, o modo completo pode confundir alguns jogos antigos. Se isso acontecer, feche o programa e reconecte o controle.
- O HidHide, usado com o DS4Windows, pode esconder o controle. Nesse caso, adicione `DualSenseBateria.exe` às exceções dele.

## Desinstalação

1. Desmarque **Iniciar com o Windows** no menu e clique em **Sair**.
2. Apague a pasta `%LOCALAPPDATA%\DualSenseBateria`.

## Novidades

Veja o que mudou em cada versão no [CHANGELOG](CHANGELOG.md).

## Referência

O formato dos pacotes foi conferido no driver [hid-playstation](https://github.com/torvalds/linux/blob/master/drivers/hid/hid-playstation.c) do Linux.

---

Projeto independente, sem vínculo com a Sony. DualSense e PS5 são marcas da Sony Interactive Entertainment.
