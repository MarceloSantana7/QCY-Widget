<div align="center">

# QCY Widget

**O controle do seu QCY MeloBuds Pro, direto no Windows 11.**

Troque o cancelamento de ruído e veja a bateria sem pegar o celular. Controle a música e o volume sem trocar de janela.

[![Baixar](https://img.shields.io/badge/Baixar-instalador-0A84FF?style=for-the-badge)](../../releases/latest)

![Windows 11](https://img.shields.io/badge/Windows-11-0078D4?style=flat-square)
![C# e WPF](https://img.shields.io/badge/C%23-WPF-512BD4?style=flat-square)
![Sem dependências](https://img.shields.io/badge/depend%C3%AAncias-nenhuma-30B158?style=flat-square)
[![Licença MIT](https://img.shields.io/badge/licen%C3%A7a-MIT-lightgrey?style=flat-square)](LICENSE)

<img src="docs/widget.png" width="760" alt="O widget nos temas escuro e claro: bateria dos dois lados, modos de ruído, controles de música e volume">

</div>

## O que ele faz

- **Controle de ruído.** Cancelamento, transparência e normal, com as mesmas opções do app do celular: cinco ambientes de cancelamento e sete níveis de transparência.
- **Bateria de cada lado.** A cor avisa antes de acabar.
- **Música.** Anterior, pausar e próxima, no app que estiver tocando.
- **Volume.** Uma barra para arrastar, e um clique no alto-falante para silenciar.
- **Sempre à mão.** Fica por cima das janelas, ou escondido na bandeja e ainda conectado, pronto para reabrir na hora.
- **Com a cara do Windows 11.** Fundo translúcido, tema claro e escuro automáticos.
- **Leve e discreto.** Um único programa pequeno, sem conta, sem anúncios e sem acesso à internet.

<div align="center">

<img src="docs/bateria.png" width="760" alt="Bateria verde com 92%, laranja com 38% e vermelha com 14%">

| Verde | Laranja | Vermelho |
| :---: | :---: | :---: |
| acima de 40% | de 21% a 40% | 20% ou menos |

</div>

## Instalação

1. Pareie o fone com o PC normalmente, pelo Bluetooth do Windows.
2. Baixe o `QCY-Widget-Instalador.exe` na [página de versões](../../releases/latest) e abra.
3. Tire o fone do estojo e feche o app da QCY no celular. A primeira conexão costuma levar uns 10 segundos.

Não precisa de administrador. Para atualizar, é só abrir o instalador novo. Para remover, use **Configurações > Aplicativos** do Windows.

> [!NOTE]
> O instalador não tem assinatura digital, então o Windows pode mostrar o aviso "O Windows protegeu o computador". Se você confia no projeto, clique em **Mais informações** e depois em **Executar assim mesmo**. Se preferir, [compile você mesmo](#compilar): leva segundos e não exige instalar nada.

## Como usar

| Para | Faça |
| --- | --- |
| Mostrar ou esconder | Clique no ícone da bandeja, perto do relógio |
| Mudar de lugar | Arraste por qualquer área vazia; ele lembra a posição |
| Iniciar com o Windows | Botão direito no widget ou no ícone |
| Usar o app do celular | Botão direito > **Sair e liberar o fone** |

## Perguntas comuns

<details>
<summary><b>Funciona com outros fones da QCY?</b></summary>
<br>

Só foi testado no **MeloBuds Pro** (firmware 2.0.4). Outros modelos podem usar o mesmo protocolo, mas com outros códigos de modo, então não há garantia. Se você testar, conte o resultado em uma [issue](../../issues).

</details>

<details>
<summary><b>Fica em "Procurando…" e não conecta</b></summary>
<br>

O fone aceita uma conexão de controle por vez. Feche o app da QCY no celular, confira se o fone está fora do estojo e pareado com o PC, e aguarde alguns segundos.

</details>

<details>
<summary><b>O modo de ruído não troca</b></summary>
<br>

O próprio fone recusa a troca quando só um lado está ligado. Coloque os dois no ouvido e tente de novo.

</details>

<details>
<summary><b>Anterior e próxima estão apagados</b></summary>
<br>

O app ou site que está tocando não aceita pular faixa naquele momento. Os botões reacendem sozinhos quando ele permitir.

</details>

<details>
<summary><b>O volume mudou nos alto-falantes, não no fone</b></summary>
<br>

A barra controla a saída de som padrão do Windows, como as teclas de volume do teclado. Escolha o fone como saída nas configurações de som.

</details>

<details>
<summary><b>Por que não mostra a bateria do estojo?</b></summary>
<br>

O fone testado não informou esse valor ao PC em nenhuma leitura.

</details>

## Compilar

O projeto usa só o compilador C# que já vem no Windows. Não precisa de Visual Studio nem de SDK.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

O programa avulso e o instalador saem na pasta `dist`.

| Arquivo | Papel |
| --- | --- |
| `QcyClient.cs` | Bluetooth: encontra o fone, conecta, lê e troca o modo |
| `Som.cs` | Volume e música, pelo Windows |
| `Widget.cs`, `Widget.xaml` | Janela, bandeja e menu |
| `Ui.cs` | Tema, fundo translúcido e controles |
| `Instalador.cs`, `Instalador.xaml` | Instalação e remoção |
| `Comum.cs` | Nomes e caminhos compartilhados |
| `icone.ps1` | Desenha o ícone |

Quer entender como o PC conversa com o fone? As mensagens, as medições e as armadilhas estão em [docs/PROTOCOLO.md](docs/PROTOCOLO.md).

## Créditos

Projetos que ajudaram a entender o protocolo, sem código copiado: [Quicky](https://github.com/hui1601/Quicky), [OpenQCY](https://github.com/HttpKiwi/OpenQCY) e [OpenQCY Desktop](https://github.com/GiorgioRafael/OpenQCY-Desktop).

## Licença

[MIT](LICENSE). Projeto independente, sem vínculo com a QCY. "QCY" e "MeloBuds" são marcas de seus donos.
