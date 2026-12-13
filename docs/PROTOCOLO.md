# Como o widget conversa com o fone

Tudo aqui foi medido em um QCY MeloBuds Pro com firmware 2.0.4. Não é documentação oficial.

## Mensagens

Bluetooth LE, serviço `A001`:

| Característica | Uso |
| --- | --- |
| `1001` | Comandos (escrita sem resposta) |
| `1002` | Avisos do fone |
| `0008` | Bateria |

O fone anuncia com o ID de fabricante `0x521C`, em um endereço aleatório próprio. O endereço clássico vem dentro do anúncio, e é por ele que o widget reconhece o fone pareado com o PC e ignora os de vizinhos.

- Consultar o modo: `FF 03 FE 01 17`
- Trocar o modo: `FF 05 17 03 <modo> <cena> <nível>`

| Modo | Bytes |
| --- | --- |
| Cancelamento: Auto / Interno / Trajeto / Ruidoso / Vento | `01 05 00` / `01 01 02` / `01 02 02` / `01 03 02` / `01 04 00` |
| Transparência, do mínimo ao máximo | `03 02 00`, depois `03 01 01` até `03 01 06` |
| Normal | `02 00 00` |

> [!WARNING]
> Os opcodes `01`, `02` e `03` são de reset e de apagar pareamento. O programa nunca os envia. Não mande comandos por tentativa.

## Comportamentos que o código respeita

- Com um lado só ligado, o fone recusa a troca e devolve na hora o modo antigo.
- Aplicar leva de 0,5 a 2,5 s, e até 6 s logo após entrar no Auto. Reenviar nesse meio tempo atrasa.
- Só há uma conexão de controle por vez: PC ou app do celular.
- No intervalo de conexão padrão do Windows, o enlace cai em cerca de 0,3 s, sempre (causa desconhecida). Com `ThroughputOptimized` ele se estabelece, às vezes após algumas quedas de 0,1 s.
- Manter `ThroughputOptimized` depois de conectar faz o enlace cair no meio da leitura dos serviços. Por isso, 0,4 s após conectar, o pedido passa para `Balanced`, e volta se cair.
- A bateria tem um terceiro byte, do estojo, mas ele veio `00` em todas as leituras: dois lados em uso, um lado só, e ambos no estojo ainda conectados ao PC, inclusive com o estojo na tomada. Nesse teste o bit de carga dos fones também não ligou, então talvez eles não estivessem encaixados.

## Tempo de conexão

Teste alternado, 5 conexões de cada, do zero até o fone informar o modo (Intel AC 9560, Wi-Fi em 2,4 GHz):

| | Tempos (s) | Quedas no meio da leitura |
| --- | --- | --- |
| Antes | 8,9 / 10,4 / 29,6 / 33,7 / 36,0 | 6 |
| Pedido `Balanced` após conectar | 10,3 / 11,2 / 11,3 / 11,4 / 11,8 | 0 |

- O motivo do ganho é desconhecido: o Windows continua informando 15 ms de intervalo e 2 s de limite.
- A busca pelo anúncio leva de 0,2 a 3 s. O que resta é quase todo a leitura dos serviços, de 2 a 8 s após o enlace subir.
- `BluetoothCacheMode.Cached` não ajudou: a leitura continuou lenta e as quedas, iguais.

## Música e volume

Não passam pelo protocolo do fone. O volume usa o Core Audio (`IAudioEndpointVolume`) na saída padrão, e a música usa o `GlobalSystemMediaTransportControlsSessionManager`. O estado é lido a cada 0,4 s, só com o widget visível; o custo medido ficou abaixo de 0,5% de um núcleo.

## Pista não explorada

O fone também abre canais RFCOMM no Bluetooth clássico (`1101`, `7033`, `7034`) em 0,15 a 0,4 s. O `1101` responde `07 1E 01 FE 03 C9 01 FA` à consulta de modo, em formato não documentado; o `7033` não respondeu às leituras do SoundProtocol3936. Só vale seguir capturando o tráfego do app oficial, nunca enviando comandos por tentativa.
